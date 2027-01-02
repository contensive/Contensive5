
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
//
namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// Tells the other processes of a site that the whole cache was cleared. Job 20270101-contensive5-cache-after-install.
    /// The local memory cache exists once per process. The website, the task service and cc.exe each have their own, so a clear in one
    /// was not seen by the others. invalidateAll writes a small marker file in the site's private folder, and every process checks it.
    /// Not used with Redis, where the clear date is already shared.
    /// This class has no dependency on CoreController so it can be unit tested on its own (ProcessorTests links this file).
    /// </summary>
    /// <remarks>
    /// Rules:
    /// 1. The file holds the UTC clear date and a new id for each clear. A process that finds another id than the one it knows treats everything it stored
    ///    until that moment as old. It uses its own clock for that, so clock resolution, equal dates and a changed system clock cannot hide a clear.
    /// 2. The date in the file is only used the first time a process reads it. A date in the future counts as now.
    /// 3. The file time is not used. Two clears within one clock tick have the same file time, and copying a file can keep an old one.
    /// 4. The file is checked at most once per checkInterval. Other threads do not wait for the check.
    /// 5. A file that is missing, locked or not complete changes nothing. It is read again at the next check.
    /// 6. The file is overwritten, never replaced, so it keeps the permissions it inherited from the private folder.
    /// 7. Nothing in this class throws because of the file.
    /// 8. A write that failed is tried again at a later check, so a process that keeps running still tells the others. Only the end of an install outside
    ///    a web request waits for it (finishWrite), because that process is about to exit.
    /// 9. An install that changed something, and a write that found the marker locked, leave a pending file with the process id until the marker is written.
    ///    The task runner looks for it when a task process has ended, so an install that was killed still tells the others. An ASP.NET site that restarts
    ///    keeps its process id, so it looks for its own file at the first check. A file from before the process started belongs to an older process.
    /// </remarks>
    internal sealed class CacheClearMarker {
        //
        internal const string filename = "cacheCleared.txt";
        //
        /// <summary>how often the file is checked</summary>
        internal static readonly TimeSpan checkInterval = TimeSpan.FromSeconds(1);
        //
        /// <summary>the same kind of problem is logged at most once in this time</summary>
        internal static readonly TimeSpan logInterval = TimeSpan.FromHours(1);
        //
        /// <summary>failed reads in a row before it is logged. One failed read is normal while another process writes</summary>
        internal const int readFailuresBeforeLog = 3;
        //
        private const int writeAttempts = 5;
        private const int writeRetryMsec = 50;
        //
        /// <summary>pause between the tries of finishWrite</summary>
        private static readonly TimeSpan finishWriteStep = TimeSpan.FromMilliseconds(250);
        //
        /// <summary>a failed write is tried again after this time, by the next check</summary>
        internal static readonly TimeSpan writeAgainInterval = TimeSpan.FromSeconds(10);
        //
        private const string dateFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";
        private const int dateLength = 28;
        private const int contentLength = dateLength + 1 + 32;
        //
        /// <summary>one marker per private folder in this process</summary>
        private static readonly ConcurrentDictionary<string, CacheClearMarker> sharedMarkers = new(StringComparer.OrdinalIgnoreCase);
        //
        private readonly string pathFilename;
        private readonly Func<DateTime> utcNow;
        private readonly Func<TimeSpan> elapsed;
        private readonly Action<Exception, string> logProblem;
        //
        private readonly object fileLock = new();
        private long nextCheckTicks = long.MinValue;
        private long clearDateTicks;
        private volatile bool checkedOnce;
        private bool knownIdValid;
        private string knownId = "";
        private int readFailures;
        private TimeSpan? readProblemLogged;
        private TimeSpan? writeProblemLogged;
        //
        /// <summary>the last write failed, and the other processes still have to be told</summary>
        private volatile bool writePending;
        private TimeSpan writeAgainAt;
        //
        private readonly object holdLock = new();
        private int holdCount;
        private bool changedInHold;
        //
        private readonly string pendingPathFilename;
        //
        //====================================================================================================
        /// <summary>
        /// </summary>
        /// <param name="folder">the site's local private folder</param>
        /// <param name="utcNow">the clock used for cache save dates, strictly increasing</param>
        /// <param name="elapsed">elapsed time source for the check interval. Null uses a monotonic timer, tests provide their own</param>
        /// <param name="logProblem">called when the file cannot be read or written, not more than once per logInterval for each</param>
        /// <param name="processId">0 for this process, tests provide their own</param>
        internal CacheClearMarker(string folder, Func<DateTime> utcNow, Func<TimeSpan> elapsed, Action<Exception, string> logProblem, int processId = 0) {
            pathFilename = Path.Combine(folder, filename);
            if (processId == 0) {
                using Process process = Process.GetCurrentProcess();
                processId = process.Id;
            }
            pendingPathFilename = getPendingPathFilename(processId);
            this.utcNow = utcNow;
            if (elapsed == null) {
                Stopwatch timer = Stopwatch.StartNew();
                elapsed = () => timer.Elapsed;
            }
            this.elapsed = elapsed;
            this.logProblem = logProblem;
        }
        //
        //====================================================================================================
        /// <summary>
        /// The marker this process uses for a private folder. Every core of the application shares it.
        /// </summary>
        internal static CacheClearMarker getShared(string folder, Func<DateTime> utcNow, Action<Exception, string> logProblem) {
            return sharedMarkers.GetOrAdd(folder, key => new CacheClearMarker(key, utcNow, null, logProblem));
        }
        //
        //====================================================================================================
        /// <summary>
        /// Cache entries of this process saved on or before this date are not valid. DateTime.MinValue if no clear is known.
        /// Called for every cache read, so it only reads the clock unless a check is due.
        /// </summary>
        internal DateTime getClearDate() {
            if (isCheckDue()) {
                //
                // -- only the very first check is worth waiting for
                bool lockTaken = false;
                try {
                    Monitor.TryEnter(fileLock, checkedOnce ? 0 : Timeout.Infinite, ref lockTaken);
                    if (lockTaken && isCheckDue()) { check(); }
                } finally {
                    if (lockTaken) { Monitor.Exit(fileLock); }
                }
            }
            return new DateTime(Interlocked.Read(ref clearDateTicks), DateTimeKind.Utc);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Tell the other processes that the cache was cleared. Call after this process cleared its own cache.
        /// Does nothing while an install holds the signal, the install writes it when it ends.
        /// </summary>
        /// <returns>true if the file was written</returns>
        internal bool write() => !noteChange() && tryWrite(writeAttempts);
        //
        //====================================================================================================
        /// <summary>
        /// Wait until a write that failed succeeds, for example because another program has the file open. Only for a process that is about to exit, never in a
        /// web request. Other threads are not blocked during the wait. Stops when a new install holds the signal, that install then writes it.
        /// </summary>
        /// <returns>true if nothing is left to write</returns>
        internal bool finishWrite(TimeSpan maxWait) {
            for (long tries = maxWait.Ticks / finishWriteStep.Ticks; writePending && (tries > 0); tries--) {
                Thread.Sleep(finishWriteStep);
                if (noteChange()) { return false; }
                tryWrite(1);
            }
            return !writePending;
        }
        //
        private bool tryWrite(int attempts) {
            lock (fileLock) {
                string id = Guid.NewGuid().ToString("N");
                try {
                    writeFile($"{utcNow().ToString(dateFormat, CultureInfo.InvariantCulture)} {id}", attempts);
                } catch (Exception ex) {
                    //
                    // -- without the folder there is nothing to wait for
                    writePending = ex is not DirectoryNotFoundException;
                    writeAgainAt = elapsed() + writeAgainInterval;
                    //
                    // -- locked. An ASP.NET site can restart before the next try. Not when access is denied, then trying again does not help
                    if (writePending && ex is IOException) { createPendingFile(); }
                    if (isLogDue(ref writeProblemLogged)) {
                        logProblem?.Invoke(ex, $"cache clear marker [{pathFilename}] could not be written. It is tried again while this process runs. Until then, other processes of this site can use old cache entries");
                    }
                    return false;
                }
                writePending = false;
                deletePendingFile();
                //
                // -- a marker another process wrote just before this one is overwritten and can no longer be seen, so the date is read after the write
                knownId = id;
                knownIdValid = true;
                Interlocked.Exchange(ref clearDateTicks, utcNow().Ticks);
                return true;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Start of an install. write does nothing until every hold is released.
        /// </summary>
        internal void hold() {
            lock (holdLock) { Volatile.Write(ref holdCount, holdCount + 1); }
        }
        //
        /// <summary>
        /// End of an install.
        /// </summary>
        /// <returns>true if this was the last install running in this process and something changed. The caller then clears the cache, which writes the marker</returns>
        internal bool release() {
            lock (holdLock) {
                Volatile.Write(ref holdCount, holdCount - 1);
                if ((holdCount > 0) || !changedInHold) { return false; }
                changedInHold = false;
                return true;
            }
        }
        //
        /// <summary>
        /// Something in the cache was cleared. During an install this is remembered, so an install that changed nothing does not clear the cache of the others.
        /// </summary>
        /// <returns>true if an install holds the signal</returns>
        internal bool noteChange() {
            if (Volatile.Read(ref holdCount) == 0) { return false; }
            lock (holdLock) {
                if (holdCount == 0) { return false; }
                if (!changedInHold) {
                    changedInHold = true;
                    createPendingFile();
                }
                return true;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Call when another process has ended. True, once, if an install in it did not write the marker. The caller then clears the cache.
        /// </summary>
        /// <param name="processId"></param>
        /// <param name="startedUtc">a time just before that process was started. An older file is from another process that had the same id, it is only deleted</param>
        internal bool takeUnfinishedInstall(int processId, DateTime startedUtc) {
            string unfinished = getPendingPathFilename(processId);
            if (!File.Exists(unfinished)) { return false; }
            bool isOld = false;
            try {
                isOld = File.GetLastWriteTimeUtc(unfinished) < startedUtc;
                File.Delete(unfinished);
            } catch (Exception ex) {
                logProblem?.Invoke(ex, $"file [{unfinished}] could not be deleted");
            }
            return !isOld;
        }
        //
        /// <summary>
        /// True, once, if this process did not write the marker before its ASP.NET site restarted. If the file cannot be deleted the answer is false,
        /// or every restart would clear the cache again.
        /// </summary>
        private bool takeOwnPendingFile() {
            lock (holdLock) {
                if (changedInHold || !File.Exists(pendingPathFilename)) { return false; }
                try {
                    using Process process = Process.GetCurrentProcess();
                    bool isOld = File.GetLastWriteTimeUtc(pendingPathFilename) < process.StartTime.ToUniversalTime();
                    File.Delete(pendingPathFilename);
                    return !isOld;
                } catch (Exception ex) {
                    logProblem?.Invoke(ex, $"file [{pendingPathFilename}] could not be read or deleted");
                    return false;
                }
            }
        }
        //
        private string getPendingPathFilename(int processId) => Path.Combine(Path.GetDirectoryName(pathFilename), $"cacheClearPending{processId}.txt");
        //
        private void createPendingFile() {
            try {
                File.WriteAllText(pendingPathFilename, "This process still has to tell the other processes of the site that the cache was cleared, or it ended before it did.");
            } catch (Exception) {
                // -- only needed if this process is killed or its site restarts. A folder that cannot be written is logged when the marker is written
            }
        }
        //
        private void deletePendingFile() {
            //
            // -- keep it if a new install started and already changed something
            lock (holdLock) {
                if (changedInHold) { return; }
                try {
                    File.Delete(pendingPathFilename);
                } catch (Exception) {
                    // -- harmless, at most one extra clear when a later task process gets the same id
                }
            }
        }
        //
        //====================================================================================================
        //
        private bool isCheckDue() => elapsed().Ticks >= Interlocked.Read(ref nextCheckTicks);
        //
        /// <summary>
        /// Read the file and compare it with what this process knows. Call inside fileLock.
        /// </summary>
        private void check() {
            Interlocked.Exchange(ref nextCheckTicks, (elapsed() + checkInterval).Ticks);
            //
            // -- a write that failed before this ASP.NET site restarted
            if (!checkedOnce && !writePending && takeOwnPendingFile()) { writePending = true; }
            //
            // -- a write that failed earlier, one try without waiting
            if (writePending && (Volatile.Read(ref holdCount) == 0) && (elapsed() >= writeAgainAt)) { tryWrite(1); }
            try {
                if (!tryParse(readFile(), out DateTime fileDate, out string id)) { throw new InvalidDataException("The content is not complete."); }
                readFailures = 0;
                if (knownIdValid && (id == knownId)) { return; }
                //
                // -- the date is read after the file, so it is later than the clear
                DateTime clearDate = utcNow();
                if (!knownIdValid && (fileDate < clearDate)) { clearDate = fileDate; }
                knownId = id;
                knownIdValid = true;
                if (clearDate.Ticks > Interlocked.Read(ref clearDateTicks)) { Interlocked.Exchange(ref clearDateTicks, clearDate.Ticks); }
            } catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException) {
                //
                // -- normal until the first clear. If the file was deleted, keep what is known.
                // -- File.Exists is not used, it also returns false when access is denied, and that must be logged
                knownIdValid = true;
                readFailures = 0;
            } catch (Exception ex) {
                readFailures++;
                if ((readFailures >= readFailuresBeforeLog) && isLogDue(ref readProblemLogged)) {
                    logProblem?.Invoke(ex, $"cache clear marker [{pathFilename}] could not be read. This process does not see when another process clears the cache");
                }
            } finally {
                checkedOnce = true;
            }
        }
        //
        private bool isLogDue(ref TimeSpan? lastLogged) {
            TimeSpan now = elapsed();
            if (lastLogged.HasValue && (now - lastLogged.Value < logInterval)) { return false; }
            lastLogged = now;
            return true;
        }
        //
        private static bool tryParse(string content, out DateTime date, out string id) {
            date = DateTime.MinValue;
            id = "";
            if ((content.Length != contentLength) || (content[dateLength] != ' ')) { return false; }
            id = content.Substring(dateLength + 1);
            return Guid.TryParseExact(id, "N", out _)
                && DateTime.TryParseExact(content.Substring(0, dateLength), dateFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out date);
        }
        //
        private string readFile() {
            //
            // -- never block a process that writes. One byte more than expected, so a longer file is not valid
            using var stream = new FileStream(pathFilename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[contentLength + 1];
            int length = 0;
            int read;
            while ((length < buffer.Length) && ((read = stream.Read(buffer, length, buffer.Length - length)) > 0)) { length += read; }
            return Encoding.ASCII.GetString(buffer, 0, length);
        }
        //
        private void writeFile(string content, int attempts) {
            byte[] bytes = Encoding.ASCII.GetBytes(content);
            for (int attempt = 1; ; attempt++) {
                try {
                    //
                    // -- one writer at a time. The content always has the same length and is written in one call, so a reader does not see an empty file
                    using var stream = new FileStream(pathFilename, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.SetLength(bytes.Length);
                    return;
                } catch (IOException ex) when ((attempt < attempts) && ex is not DirectoryNotFoundException) {
                    Thread.Sleep(writeRetryMsec);
                }
            }
        }
    }
}
