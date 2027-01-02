using Contensive.Processor.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Contensive.Processor.Tests.UnitTests.Cache;
//
//====================================================================================================
/// <summary>
/// Job 20270101-contensive5-cache-after-install. Uses the CacheClearMarker class on its own (linked source).
/// Needs no app, database or configuration. Two processes are simulated with two instances that share one folder, each with its own cache.
/// </summary>
[TestClass()]
public class CacheClearMarkerTests {
    //
    private string folder;
    private TimeSpan elapsed = TimeSpan.Zero;
    private readonly DateTime started = DateTime.UtcNow.AddMinutes(-1);
    private DateTime clock = new(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    //
    private string pathFilename => Path.Combine(folder, CacheClearMarker.filename);
    //
    [TestInitialize]
    public void init() {
        folder = Path.Combine(Path.GetTempPath(), $"cacheClearMarker{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
    }
    //
    [TestCleanup]
    public void cleanup() {
        if (Directory.Exists(folder)) { Directory.Delete(folder, true); }
    }
    //
    //====================================================================================================
    /// <summary>
    /// A process with its own memory cache. An entry is valid if it was saved after the clear date, the rule CacheController uses.
    /// </summary>
    private sealed class FakeProcess {
        private readonly Dictionary<string, DateTime> saveDates = new();
        private DateTime ownClearDate = DateTime.MinValue;
        private long lastTicks;
        private readonly Func<DateTime> systemClock;
        public readonly CacheClearMarker marker;
        public readonly List<string> log = new();
        public readonly int id;
        private static int lastId = 1000000;
        //
        public FakeProcess(string folder, Func<DateTime> systemClock, Func<TimeSpan> elapsed, int id = 0) {
            this.id = (id != 0) ? id : Interlocked.Increment(ref lastId);
            this.systemClock = systemClock;
            marker = new CacheClearMarker(folder, now, elapsed, (ex, message) => log.Add(message), this.id);
            // -- the CacheController constructor does this
            marker.getClearDate();
        }
        /// <summary>CoreController.getUtcNowMonotonic, strictly increasing in this process only</summary>
        public DateTime now() {
            lastTicks = Math.Max(systemClock().Ticks, lastTicks + 1);
            return new DateTime(lastTicks, DateTimeKind.Utc);
        }
        public void store(string key) => store(key, now());
        public void store(string key, DateTime saveDate) => saveDates[key] = saveDate;
        public bool isValid(string key) {
            DateTime markerDate = marker.getClearDate();
            return saveDates.TryGetValue(key, out DateTime saveDate) && (saveDate > ownClearDate) && (saveDate > markerDate);
        }
        public bool invalidateAll() {
            ownClearDate = now();
            return marker.write();
        }
    }
    //
    private FakeProcess createProcess() => new(folder, () => clock, () => elapsed);
    //
    private void wait(double seconds) {
        elapsed += TimeSpan.FromSeconds(seconds);
        clock = clock.AddSeconds(seconds);
    }
    //
    // ==================================================================================================== criterion 1
    //
    [TestMethod]
    public void clear_reachesTheOtherProcess_withinTwoSeconds() {
        FakeProcess website = createProcess();
        FakeProcess installer = createProcess();
        website.store("addonCache");
        wait(10);
        Assert.IsTrue(website.isValid("addonCache"));
        Assert.IsTrue(installer.invalidateAll());
        wait(1);
        Assert.IsFalse(website.isValid("addonCache"), "an entry stored before the clear must not be used");
        //
        // -- what is stored after that is kept
        website.store("addonCache");
        Assert.IsTrue(website.isValid("addonCache"));
        wait(100);
        Assert.IsTrue(website.isValid("addonCache"));
    }
    //
    [TestMethod]
    public void clear_reachesBothWays() {
        FakeProcess website = createProcess();
        FakeProcess service = createProcess();
        service.store("a");
        website.invalidateAll();
        wait(1);
        Assert.IsFalse(service.isValid("a"));
        website.store("b");
        service.invalidateAll();
        wait(1);
        Assert.IsFalse(website.isValid("b"));
    }
    //
    // -- the clock stands still, so every date in both processes is equal
    [TestMethod]
    public void clear_isSeen_whenTheClockDoesNotMove() {
        FakeProcess website = createProcess();
        FakeProcess installer = createProcess();
        for (int i = 0; i < 100; i++) { website.store("a"); }
        installer.invalidateAll();
        elapsed += TimeSpan.FromSeconds(1);
        Assert.IsFalse(website.isValid("a"), "the website clock ran a little ahead, the clear must still count");
        website.store("a");
        Assert.IsTrue(website.isValid("a"));
        //
        // -- a second clear in the same tick
        installer.invalidateAll();
        elapsed += TimeSpan.FromSeconds(1);
        Assert.IsFalse(website.isValid("a"));
    }
    //
    [TestMethod]
    public void writer_keepsWhatItStoresAfterTheClear() {
        FakeProcess website = createProcess();
        website.store("a");
        website.invalidateAll();
        Assert.IsFalse(website.isValid("a"));
        website.store("a");
        wait(5);
        Assert.IsTrue(website.isValid("a"), "a process must not clear its cache again for its own marker");
    }
    //
    // -- two clears shortly after each other. The second writer overwrites the first marker before it could see it
    [TestMethod]
    public void writer_seesAClearItOverwrites() {
        FakeProcess website = createProcess();
        FakeProcess installer = createProcess();
        website.store("a");
        installer.invalidateAll();
        website.marker.write();
        Assert.IsFalse(website.isValid("a"));
        installer.store("b");
        wait(1);
        Assert.IsFalse(installer.isValid("b"));
    }
    //
    [TestMethod]
    public void newProcess_keepsItsEntries_whenAnOldMarkerExists() {
        createProcess().invalidateAll();
        wait(60);
        FakeProcess website = createProcess();
        website.store("routeMap");
        wait(5);
        Assert.IsTrue(website.isValid("routeMap"));
    }
    //
    // -- the system clock was set back. Without care every entry is invalid until the clock passes the marker, and an ASP.NET site restarts all that time
    [TestMethod]
    public void markerInTheFuture_doesNotBlockTheCache() {
        FakeProcess installer = createProcess();
        clock = clock.AddDays(30);
        installer.invalidateAll();
        clock = clock.AddDays(-30);
        FakeProcess website = createProcess();
        website.store("a");
        Assert.IsTrue(website.isValid("a"));
        wait(5);
        Assert.IsTrue(website.isValid("a"));
        //
        // -- and a later clear with an earlier date is still seen
        createProcess().invalidateAll();
        wait(1);
        Assert.IsFalse(website.isValid("a"));
    }
    //
    // ==================================================================================================== criterion 4
    //
    [TestMethod]
    public void listReadBeforeAClear_andStoredAfterIt_isNotUsed() {
        FakeProcess website = createProcess();
        FakeProcess installer = createProcess();
        DateTime saveDate = website.now();
        installer.invalidateAll();
        wait(0.5);
        website.store("addonCache", saveDate);
        wait(0.5);
        Assert.IsFalse(website.isValid("addonCache"));
        //
        // -- the same inside the process that clears
        saveDate = installer.now();
        installer.invalidateAll();
        installer.store("addonCache", saveDate);
        Assert.IsFalse(installer.isValid("addonCache"));
    }
    //
    // ==================================================================================================== criterion 5
    //
    [TestMethod]
    public void install_writesTheMarkerOnce() {
        FakeProcess website = createProcess();
        FakeProcess installer = createProcess();
        website.store("routeMap");
        installer.marker.hold();
        int writes = 0;
        for (int i = 0; i < 20; i++) {
            //
            // -- a dependency
            installer.marker.hold();
            installer.store("a");
            if (installer.invalidateAll()) { writes++; }
            Assert.IsFalse(installer.isValid("a"), "the installing process clears its own cache at every call");
            installer.marker.release();
            if (installer.invalidateAll()) { writes++; }
            wait(2);
            Assert.IsTrue(website.isValid("routeMap"), "the website must not restart during the install");
        }
        Assert.IsFalse(System.IO.File.Exists(pathFilename));
        installer.marker.release();
        if (installer.invalidateAll()) { writes++; }
        Assert.AreEqual(1, writes);
        wait(1);
        Assert.IsFalse(website.isValid("routeMap"));
        website.store("routeMap");
        wait(60);
        Assert.IsTrue(website.isValid("routeMap"), "one clear for the whole install");
    }
    //
    [TestMethod]
    public void overlappingInstalls_writeOnce_whenTheLastOneEnds() {
        FakeProcess installer = createProcess();
        installer.marker.hold();
        installer.marker.hold();
        installer.invalidateAll();
        Assert.IsFalse(installer.marker.release(), "the other install is still running");
        Assert.IsFalse(installer.invalidateAll());
        Assert.IsTrue(installer.marker.release(), "the last one tells the others, also if only the first one changed something");
        Assert.IsTrue(installer.invalidateAll());
    }
    //
    [TestMethod]
    public void installThatChangedNothing_hasNothingToTell() {
        FakeProcess installer = createProcess();
        installer.marker.hold();
        Assert.IsFalse(installer.marker.release());
        //
        // -- and a change in an earlier install is not remembered
        installer.marker.hold();
        installer.marker.noteChange();
        Assert.IsTrue(installer.marker.release());
        installer.marker.hold();
        Assert.IsFalse(installer.marker.release());
    }
    //
    // ==================================================================================================== an install that is killed
    //
    [TestMethod]
    public void killedInstall_isFoundOnce() {
        FakeProcess service = createProcess();
        FakeProcess installer = createProcess();
        installer.marker.hold();
        Assert.IsFalse(service.marker.takeUnfinishedInstall(installer.id, started), "nothing changed yet");
        installer.invalidateAll();
        //
        // -- the process is killed here. Another process id is not affected
        Assert.IsFalse(service.marker.takeUnfinishedInstall(installer.id + 1000, started));
        Assert.IsTrue(service.marker.takeUnfinishedInstall(installer.id, started));
        Assert.IsFalse(service.marker.takeUnfinishedInstall(installer.id, started));
    }
    //
    [TestMethod]
    public void finishedInstall_leavesNothingBehind() {
        FakeProcess service = createProcess();
        FakeProcess installer = createProcess();
        installer.marker.hold();
        installer.invalidateAll();
        Assert.IsTrue(installer.marker.release());
        Assert.IsTrue(installer.invalidateAll());
        Assert.IsFalse(service.marker.takeUnfinishedInstall(installer.id, started));
        CollectionAssert.AreEqual(new[] { pathFilename }, Directory.GetFiles(folder));
    }
    //
    [TestMethod]
    public void pendingFileOfAnOlderProcess_isDeletedAndIgnored() {
        FakeProcess service = createProcess();
        FakeProcess stopped = createProcess();
        stopped.marker.hold();
        stopped.invalidateAll();
        //
        // -- later a task gets the same process id
        Assert.IsFalse(service.marker.takeUnfinishedInstall(stopped.id, DateTime.UtcNow.AddMinutes(1)));
        Assert.AreEqual(0, Directory.GetFiles(folder).Length);
        //
        // -- and a process that finds it for its own id. The file is older than this test process
        System.IO.File.WriteAllText(pendingPathFilename(stopped.id), "");
        System.IO.File.SetLastWriteTimeUtc(pendingPathFilename(stopped.id), DateTime.UtcNow.AddYears(-1));
        _ = restart(stopped);
        Assert.AreEqual(0, Directory.GetFiles(folder).Length, "no marker, so no other process clears its cache");
    }
    //
    // ==================================================================================================== an ASP.NET site that restarts, in the same process
    //
    private string pendingPathFilename(int id) => Path.Combine(folder, $"cacheClearPending{id}.txt");
    //
    private FakeProcess restart(FakeProcess process) => new(folder, () => clock, () => elapsed, process.id);
    //
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void lockedFile_isWrittenAfterARestart(bool install) {
        FakeProcess service = createProcess();
        FakeProcess website = createProcess();
        website.invalidateAll();
        wait(1);
        service.isValid("");
        service.store("a");
        using (new FileStream(pathFilename, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
            if (install) {
                website.marker.hold();
                website.invalidateAll();
                Assert.IsTrue(website.marker.release());
            }
            Assert.IsFalse(website.invalidateAll());
        }
        website = restart(website);
        website.store("routeMap");
        wait(1);
        Assert.IsFalse(service.isValid("a"), "the other process is told after the restart");
        CollectionAssert.AreEqual(new[] { pathFilename }, Directory.GetFiles(folder));
        //
        // -- and only once, and the site does not restart again
        service.store("a");
        for (int i = 0; i < 30; i++) { wait(1); Assert.IsTrue(website.isValid("routeMap")); Assert.IsTrue(service.isValid("a")); }
        website = restart(website);
        wait(1);
        Assert.IsTrue(service.isValid("a"));
    }
    //
    [TestMethod]
    public void lockedFile_stillLockedAfterTheRestart_restartsTheSiteOnceMore() {
        FakeProcess website = createProcess();
        website.invalidateAll();
        wait(1);
        using (new FileStream(pathFilename, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
            Assert.IsFalse(website.invalidateAll());
            website = restart(website);
            website.store("routeMap");
            wait(1);
            Assert.IsTrue(website.isValid("routeMap"));
        }
        //
        // -- a route map that is not valid restarts the site
        int restarts = 0;
        for (int i = 0; i < 60; i++) {
            wait(1);
            if (website.isValid("routeMap")) { continue; }
            restarts++;
            website = restart(website);
            website.store("routeMap");
        }
        Assert.AreEqual(1, restarts);
    }
    //
    // ==================================================================================================== criterion 6
    //
    [TestMethod]
    public void file_isCheckedOncePerSecond() {
        FakeProcess website = createProcess();
        FakeProcess installer = createProcess();
        website.store("a");
        installer.invalidateAll();
        elapsed += TimeSpan.FromMilliseconds(999);
        Assert.IsTrue(website.isValid("a"), "the next check is not due yet");
        elapsed += TimeSpan.FromMilliseconds(1);
        Assert.IsFalse(website.isValid("a"));
    }
    //
    // ==================================================================================================== criterion 8
    //
    [TestMethod]
    public void missingFileAndFolder_doNotThrow() {
        FakeProcess website = createProcess();
        website.store("a");
        for (int i = 0; i < 10; i++) { Assert.IsTrue(website.isValid("a")); wait(1); }
        Assert.AreEqual(0, website.log.Count, "no file is normal before the first clear");
        //
        Directory.Delete(folder, true);
        Assert.IsFalse(website.invalidateAll());
        Assert.IsFalse(website.isValid("a"), "the process still clears its own cache");
        website.store("a");
        for (int i = 0; i < 50; i++) { website.invalidateAll(); wait(1); }
        Assert.AreEqual(1, website.log.Count, "the same problem is logged once");
        wait(3600);
        website.invalidateAll();
        Assert.AreEqual(2, website.log.Count);
    }
    //
    [TestMethod]
    public void deletedFile_isNotAClear_andTheNextClearIsSeen() {
        FakeProcess website = createProcess();
        FakeProcess installer = createProcess();
        installer.invalidateAll();
        wait(1);
        website.isValid("");
        website.store("a");
        System.IO.File.Delete(pathFilename);
        wait(1);
        Assert.IsTrue(website.isValid("a"));
        installer.invalidateAll();
        wait(1);
        Assert.IsFalse(website.isValid("a"));
    }
    //
    [TestMethod]
    [DataRow("")]
    [DataRow("2027-01-01T12:00:00.0000000Z")]
    [DataRow("2027-01-01T12:00:00.0000000Z 0123456789")]
    [DataRow("not a marker")]
    [DataRow("2027-99-01T12:00:00.0000000Z 0123456789abcdef0123456789abcdef")]
    [DataRow("2027-01-01T12:00:00.0000000Z 0123456789abcdef0123456789abcdef and more")]
    public void incompleteFile_changesNothing_andIsRepairedByTheNextClear(string content) {
        FakeProcess website = createProcess();
        website.store("a");
        System.IO.File.WriteAllText(pathFilename, content);
        for (int i = 0; i < 20; i++) { wait(1); Assert.IsTrue(website.isValid("a")); }
        Assert.AreEqual(1, website.log.Count);
        Assert.IsTrue(createProcess().invalidateAll());
        wait(1);
        Assert.IsFalse(website.isValid("a"));
    }
    //
    [TestMethod]
    public void oneFailedRead_isNotLogged() {
        FakeProcess website = createProcess();
        System.IO.File.WriteAllText(pathFilename, "");
        wait(1);
        website.isValid("a");
        createProcess().invalidateAll();
        wait(1);
        website.isValid("a");
        Assert.AreEqual(0, website.log.Count);
    }
    //
    [TestMethod]
    public void lockedFile_doesNotThrow_andTheClearIsSeenLater() {
        FakeProcess website = createProcess();
        FakeProcess installer = createProcess();
        installer.invalidateAll();
        wait(1);
        website.isValid("");
        website.store("a");
        using (var stream = new FileStream(pathFilename, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
            for (int i = 0; i < 5; i++) { wait(1); Assert.IsTrue(website.isValid("a")); }
            Assert.IsFalse(installer.invalidateAll());
        }
        Assert.AreEqual(1, website.log.Count);
        Assert.AreEqual(1, installer.log.Count);
        Assert.IsTrue(installer.invalidateAll());
        wait(1);
        Assert.IsFalse(website.isValid("a"));
    }
    //
    // -- a folder with the name of the marker cannot be opened: UnauthorizedAccessException, and File.Exists returns false, the same as when access is denied
    [TestMethod]
    public void deniedFile_isLogged_andDoesNotThrow() {
        Directory.CreateDirectory(pathFilename);
        FakeProcess website = createProcess();
        website.store("a");
        for (int i = 0; i < 10; i++) { Assert.IsTrue(website.isValid("a")); wait(1); }
        Assert.AreEqual(1, website.log.Count, "a marker that cannot be read must be in the log");
        Assert.IsFalse(website.invalidateAll());
        Assert.AreEqual(2, website.log.Count);
    }
    //
    [TestMethod]
    public void failedFirstRead_theNextReadUsesTheDateInTheFile() {
        createProcess().invalidateAll();
        wait(60);
        FakeProcess website;
        using (new FileStream(pathFilename, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
            website = createProcess();
            website.store("a");
        }
        wait(1);
        Assert.IsTrue(website.isValid("a"), "the clear was before this process started");
        //
        // -- a clear while the first read fails
        using (new FileStream(pathFilename, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
            website = createProcess();
            website.store("a");
        }
        wait(0.5);
        createProcess().invalidateAll();
        wait(0.5);
        Assert.IsFalse(website.isValid("a"));
        website.store("a");
        wait(5);
        Assert.IsTrue(website.isValid("a"));
    }
    //
    [TestMethod]
    public void lockedFile_isWrittenLater_byAProcessThatKeepsRunning() {
        FakeProcess service = createProcess();
        FakeProcess website = createProcess();
        service.invalidateAll();
        wait(1);
        website.isValid("");
        website.store("a");
        using (new FileStream(pathFilename, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { Assert.IsFalse(service.invalidateAll()); }
        service.isValid("");
        wait(1);
        service.isValid("");
        wait(1);
        Assert.IsTrue(website.isValid("a"), "the time to try again is not reached");
        wait(CacheClearMarker.writeAgainInterval.TotalSeconds);
        service.isValid("");
        wait(1);
        Assert.IsFalse(website.isValid("a"));
        //
        // -- once
        website.store("a");
        for (int i = 0; i < 30; i++) { wait(1); service.isValid(""); Assert.IsTrue(website.isValid("a")); }
    }
    //
    [TestMethod]
    public void lockedFile_isWritten_whenAnInstallerWaits() {
        FakeProcess website = createProcess();
        FakeProcess installer = createProcess();
        installer.invalidateAll();
        wait(1);
        website.isValid("");
        website.store("a");
        using var stream = new FileStream(pathFilename, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.IsFalse(installer.invalidateAll());
        using (Task unlock = Task.Run(() => { Thread.Sleep(1000); stream.Dispose(); })) {
            Assert.IsTrue(installer.marker.finishWrite(TimeSpan.FromSeconds(10)));
            unlock.Wait();
        }
        wait(1);
        Assert.IsFalse(website.isValid("a"));
        Assert.IsTrue(installer.marker.finishWrite(TimeSpan.FromHours(1)), "nothing to write, no wait");
    }
    //
    [TestMethod]
    public void writersAndReaders_atTheSameTime() {
        //
        // -- real clocks, two processes that write and two that read
        using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        long ticks = 0;
        List<FakeProcess> processes = Enumerable.Range(0, 4).Select(_ => new FakeProcess(folder, () => DateTime.UtcNow, () => TimeSpan.FromSeconds(Interlocked.Increment(ref ticks)))).ToList();
        int written = 0;
        Task[] tasks = processes.Select((process, index) => Task.Run(() => {
            while (!timer.IsCancellationRequested) {
                if (index < 2) {
                    if (process.marker.write()) { Interlocked.Increment(ref written); }
                } else {
                    process.marker.getClearDate();
                }
            }
        })).ToArray();
        Task.WaitAll(tasks);
        Assert.IsTrue(written > 0);
        //
        // -- everyone still sees the last clear
        foreach (FakeProcess process in processes) { process.store("a"); }
        FakeProcess last = createProcess();
        Assert.IsTrue(last.marker.write());
        foreach (FakeProcess process in processes) { Assert.IsFalse(process.isValid("a")); }
    }
}
