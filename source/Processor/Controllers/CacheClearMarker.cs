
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
        private int holdCount;
        //
        //====================================================================================================
        /// <summary>
        /// </summary>
        /// <param name="folder">the site's local private folder</param>
        /// <param name="utcNow">the clock used for cache save dates, strictly increasing</param>
        /// <param name="elapsed">elapsed time source for the check interval. Null uses a monotonic timer, tests provide their own</param>
        /// <param name="logProblem">called when the file cannot be read or written, not more than once per logInterval for each</param>
        internal CacheClearMarker(string folder, Func<DateTime> utcNow, Func<TimeSpan> elapsed, Action<Exception, string> logProblem) {
            pathFilename = Path.Combine(folder, filename);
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
        internal bool write() {
            lock (fileLock) {
                if (Volatile.Read(ref holdCount) > 0) { return false; }
                string id = Guid.NewGuid().ToString("N");
                try {
                    writeFile($"{utcNow().ToString(dateFormat, CultureInfo.InvariantCulture)} {id}");
                } catch (Exception ex) {
                    if (isLogDue(ref writeProblemLogged)) {
                        logProblem?.Invoke(ex, $"cache clear marker [{pathFilename}] could not be written. Other processes of this site can use old cache entries until the cache is cleared there");
                    }
                    return false;
                }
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
        internal void hold() => Interlocked.Increment(ref holdCount);
        //
        /// <summary>
        /// End of an install. The caller then clears the cache, which writes the marker if no other install is running in this process.
        /// </summary>
        internal void release() => Interlocked.Decrement(ref holdCount);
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
            try {
                if (!File.Exists(pathFilename)) {
                    //
                    // -- normal until the first clear. If the file was deleted, keep what is known
                    knownIdValid = true;
                    readFailures = 0;
                    return;
                }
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
        private void writeFile(string content) {
            byte[] bytes = Encoding.ASCII.GetBytes(content);
            for (int attempt = 1; ; attempt++) {
                try {
                    //
                    // -- one writer at a time. The content always has the same length and is written in one call, so a reader does not see an empty file
                    using var stream = new FileStream(pathFilename, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.SetLength(bytes.Length);
                    return;
                } catch (IOException ex) when ((attempt < writeAttempts) && ex is not DirectoryNotFoundException) {
                    Thread.Sleep(writeRetryMsec);
                }
            }
        }
    }
}
