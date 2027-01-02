using Contensive.Processor.Controllers;
using Contensive.Processor.Models.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Contensive.Processor.Tests.UnitTests.Cache;
//
//====================================================================================================
/// <summary>
/// Job 20270101-contensive5-cache-after-install. The real CacheController with the clear marker file.
/// Needs no app, database or configuration: the core is created without its constructor and has only a server and an app configuration.
/// The other process is simulated with its own CacheClearMarker (linked source, so it shares nothing with the one in Processor).
/// </summary>
[TestClass()]
public class CacheControllerClearMarkerTests {
    //
    private string folder;
    private string appName;
    private CacheClearMarker otherProcess;
    //
    private string pathFilename => Path.Combine(folder, CacheClearMarker.filename);
    //
    [TestInitialize]
    public void init() {
        appName = $"cacheClear{Guid.NewGuid():N}";
        folder = Path.Combine(Path.GetTempPath(), appName);
        Directory.CreateDirectory(folder);
        otherProcess = new CacheClearMarker(folder, () => DateTime.UtcNow, null, null);
    }
    //
    [TestCleanup]
    public void cleanup() {
        if (Directory.Exists(folder)) { Directory.Delete(folder, true); }
    }
    //
    private CoreController createCore(bool enableRemoteCache = false) => CacheTestCore.create(appName, folder, enableRemoteCache);
    //
    private static void waitForCheck() => Thread.Sleep(1100);
    //
    private static long getStamp(CoreController core) {
        object[] arguments = { 0L };
        typeof(CacheController).GetMethod("tryGetGlobalInvalidationStamp", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(core.cache, arguments);
        return (long)arguments[0];
    }
    //
    private static readonly List<CacheKeyHashClass> noDependencies = new();
    //
    // ==================================================================================================== criterion 1 and 3
    //
    [TestMethod]
    public void clearInAnotherProcess_isSeenByANewAndByALongLivedCore() {
        CoreController longLived = createCore();
        longLived.cache.storeObject("key", "old");
        Assert.AreEqual("old", longLived.cache.getText("key"));
        long stampBefore = getStamp(longLived);
        //
        Assert.IsTrue(otherProcess.write());
        waitForCheck();
        Assert.AreEqual("", longLived.cache.getText("key"), "the core that already read the clear date must see the newer marker");
        Assert.AreEqual("", createCore().cache.getText("key"));
        Assert.IsTrue(getStamp(longLived) > stampBefore, "process-wide caches like TableColumnNameCache follow the stamp");
        //
        longLived.cache.storeObject("key", "new");
        Assert.AreEqual("new", longLived.cache.getText("key"));
        waitForCheck();
        Assert.AreEqual("new", createCore().cache.getText("key"));
    }
    //
    [TestMethod]
    public void invalidateAll_tellsTheOtherProcess_andClearsThisOne() {
        CoreController core = createCore();
        DateTime before = otherProcess.getClearDate();
        core.cache.storeObject("key", "old");
        core.cache.invalidateAll();
        Assert.AreEqual("", core.cache.getText("key"));
        core.cache.storeObject("key", "new");
        waitForCheck();
        Assert.IsTrue(otherProcess.getClearDate() > before);
        Assert.AreEqual("new", core.cache.getText("key"), "this process must not clear again for its own marker");
    }
    //
    // ==================================================================================================== criterion 4
    //
    [TestMethod]
    public void listReadBeforeTheClear_andStoredAfterIt_isNotUsed() {
        CoreController core = createCore();
        Assert.AreEqual("", core.cache.getText("list"));
        DateTime saveDate = core.dateTimeNowMonotonic;
        Assert.IsTrue(otherProcess.write());
        waitForCheck();
        //
        // -- this process saw the clear before the list is stored
        _ = getStamp(core);
        core.cache.storeObject("list", "old", noDependencies, saveDate);
        Assert.AreEqual("", core.cache.getText("list"));
        core.cache.storeObject("list", "new", noDependencies, core.dateTimeNowMonotonic);
        Assert.AreEqual("new", core.cache.getText("list"));
    }
    //
    // ==================================================================================================== criterion 5
    //
    [TestMethod]
    public void install_writesTheMarkerOnce_atTheEndOfTheOutermostScope() {
        CoreController core = createCore();
        using (core.cache.beginInstall()) {
            using (core.cache.beginInstall()) {
                core.cache.storeObject("key", "old");
                core.cache.invalidateAll();
                Assert.AreEqual("", core.cache.getText("key"), "the installing process clears its own cache at every call");
            }
            core.cache.invalidateAll();
            //
            // -- an addon that runs during the install can use its own cp
            using (createCore().cache.beginInstall()) { }
            createCore().cache.invalidateAll();
            Assert.IsFalse(System.IO.File.Exists(pathFilename), "nothing is written before the install ends");
            core.cache.storeObject("key", "old");
        }
        Assert.IsTrue(System.IO.File.Exists(pathFilename));
        Assert.AreEqual("", core.cache.getText("key"), "the end of the install clears the cache");
    }
    //
    [TestMethod]
    public void install_writesTheMarker_whenItThrows() {
        CoreController core = createCore();
        Assert.ThrowsException<InvalidOperationException>(() => {
            using (core.cache.beginInstall()) {
                //
                // -- a record was saved, but the install did not reach its own clear
                core.cache.invalidateTableDependencyKey("ccaggregatefunctions");
                throw new InvalidOperationException("install failed");
            }
        });
        Assert.IsTrue(System.IO.File.Exists(pathFilename));
        //
        // -- the hold is released, the next clear writes again
        string content = System.IO.File.ReadAllText(pathFilename);
        core.cache.invalidateAll();
        Assert.AreNotEqual(content, System.IO.File.ReadAllText(pathFilename));
    }
    //
    [TestMethod]
    public void install_writesTheMarker_whenTheListsCannotBeCleared() {
        CoreController core = createCore();
        // -- CacheRuntimeController.clear needs private files, and that throws for a disabled app
        core.appConfig.enabled = false;
        using (core.cache.beginInstall()) { core.cache.invalidateAll(); }
        Assert.IsTrue(System.IO.File.Exists(pathFilename));
    }
    //
    [TestMethod]
    public void install_thatChangedNothing_writesNothing() {
        CoreController core = createCore();
        using (core.cache.beginInstall()) { using (core.cache.beginInstall()) { core.cache.storeObject("key", "value"); } }
        Assert.AreEqual(0, Directory.GetFiles(folder).Length);
        Assert.AreEqual("value", core.cache.getText("key"));
    }
    //
    [TestMethod]
    public void overlappingInstalls_onTwoThreads_writeOnce() {
        using var bothStarted = new Barrier(2);
        using var firstEnded = new ManualResetEventSlim();
        Task first = Task.Run(() => {
            CoreController core = createCore();
            using (core.cache.beginInstall()) {
                bothStarted.SignalAndWait();
                core.cache.invalidateAll();
            }
            Assert.IsFalse(System.IO.File.Exists(pathFilename), "the second install is still running");
            firstEnded.Set();
        });
        Task second = Task.Run(() => {
            CoreController core = createCore();
            using (core.cache.beginInstall()) {
                bothStarted.SignalAndWait();
                firstEnded.Wait(TimeSpan.FromSeconds(30));
            }
            Assert.IsTrue(System.IO.File.Exists(pathFilename));
        });
        Task.WaitAll(first, second);
    }
    //
    [TestMethod]
    public void lockedMarker_atTheEndOfAnInstall_isWritten_butAPageDoesNotWait() {
        createCore().cache.invalidateAll();
        string content = System.IO.File.ReadAllText(pathFilename);
        //
        // -- a page request
        CoreController page = createCore();
        typeof(CoreController).GetProperty("isWebRequest").SetValue(page, true);
        using (new FileStream(pathFilename, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            using (page.cache.beginInstall()) { page.cache.invalidateAll(); }
            Assert.IsTrue(timer.ElapsedMilliseconds < 2000, $"{timer.ElapsedMilliseconds} ms");
        }
        Assert.AreEqual(content, System.IO.File.ReadAllText(pathFilename));
        //
        // -- cc or a background process
        var stream = new FileStream(pathFilename, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Task unlock = Task.Run(() => { Thread.Sleep(3000); stream.Dispose(); });
        CoreController installer = createCore();
        using (installer.cache.beginInstall()) { installer.cache.invalidateAll(); }
        unlock.Wait();
        Assert.AreNotEqual(content, System.IO.File.ReadAllText(pathFilename));
    }
    //
    [TestMethod]
    public void killedInstall_clearsTheCacheOnce_andOtherEndedTasksDoNothing() {
        const int installerId = 123456789;
        DateTime started = DateTime.UtcNow.AddMinutes(-1);
        var installer = new CacheClearMarker(folder, () => DateTime.UtcNow, null, null, installerId);
        installer.hold();
        installer.write();
        //
        // -- finishInstallOfEndedProcess is what the task runner calls
        MethodInfo processEnded = typeof(CacheController).GetMethod("finishInstallOfEndedProcess", BindingFlags.Instance | BindingFlags.NonPublic);
        CoreController service = createCore();
        processEnded.Invoke(service.cache, new object[] { installerId + 1, started });
        Assert.IsFalse(System.IO.File.Exists(pathFilename), "a task that was not an install");
        processEnded.Invoke(service.cache, new object[] { installerId, started });
        string content = System.IO.File.ReadAllText(pathFilename);
        processEnded.Invoke(service.cache, new object[] { installerId, started });
        Assert.AreEqual(content, System.IO.File.ReadAllText(pathFilename), "only once");
    }
    //
    // -- the task runner marks the task as failed after this call
    [TestMethod]
    public void killedInstall_anErrorInTheClear_doesNotStopTheTaskRunner() {
        const int installerId = 123456788;
        var installer = new CacheClearMarker(folder, () => DateTime.UtcNow, null, null, installerId);
        installer.hold();
        installer.write();
        CoreController service = createCore();
        _ = service.cache.getText("key");
        //
        // -- without an app configuration invalidateAll throws
        service.appConfig = null;
        Assert.ThrowsException<NullReferenceException>(() => service.cache.invalidateAll());
        MethodInfo processEnded = typeof(CacheController).GetMethod("finishInstallOfEndedProcess", BindingFlags.Instance | BindingFlags.NonPublic);
        processEnded.Invoke(service.cache, new object[] { installerId, DateTime.UtcNow.AddMinutes(-1) });
        Assert.AreEqual(0, Directory.GetFiles(folder).Length, "the pending file was found");
    }
    //
    // -- cc --housekeep
    [TestMethod]
    public void invalidateAllInThisProcess_doesNotWriteTheMarker() {
        CoreController core = createCore();
        core.cache.storeObject("key", "old");
        core.cache.invalidateAllInThisProcess();
        Assert.AreEqual("", core.cache.getText("key"));
        Assert.IsFalse(System.IO.File.Exists(pathFilename));
    }
    //
    [TestMethod]
    [DataRow(-1, 500, false)] // nvarchar(max)
    [DataRow(255, 500, true)]
    [DataRow(500, 500, false)]
    [DataRow(1000, 500, false)]
    public void housekeeping_widensOnlyAColumnThatIsTooShort(int columnLength, int textLength, bool expected) {
        MethodInfo isColumnTooShort = typeof(Contensive.Processor.Addons.Housekeeping.ContentFieldClass).GetMethod("isColumnTooShort", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.AreEqual(expected, isColumnTooShort.Invoke(null, new object[] { columnLength, textLength }));
    }
    //
    // ==================================================================================================== an address the iis site does not know
    //
    private static Func<bool> createClearedCheck(CoreController core, DateTime saveDate)
        => (Func<bool>)typeof(CacheController).GetMethod("createClearedCheck", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(core.cache, new object[] { saveDate });
    //
    // -- a site that starts: the core reads the marker, then the routes are built
    private Func<bool> startSite(bool enableRemoteCache = false) {
        CoreController core = createCore(enableRemoteCache);
        _ = core.cache;
        return createClearedCheck(core, core.dateTimeNowMonotonic);
    }
    //
    [TestMethod]
    public void unknownAddress_isCheckedAgain_onlyAfterAClear() {
        Func<bool> routesCleared = startSite();
        Assert.IsFalse(routesCleared(), "no marker file");
        Assert.IsTrue(otherProcess.write());
        waitForCheck();
        Assert.IsTrue(routesCleared());
        //
        // -- default.aspx restarted the site
        routesCleared = startSite();
        Assert.IsFalse(routesCleared());
        waitForCheck();
        Assert.IsFalse(routesCleared(), "the same address must get the normal 404, or the site restarts again and again");
        //
        // -- a clear in the website itself
        createCore().cache.invalidateAll();
        Assert.IsTrue(routesCleared());
    }
    //
    // -- a new folder is a new process here, the marker of a folder is kept for the life of the process
    [TestMethod]
    [DataRow(30)]
    [DataRow(-30)]
    public void unknownAddress_afterARestart_withAnotherClock_isNotCheckedAgain(int days) {
        Assert.IsTrue(new CacheClearMarker(folder, () => DateTime.UtcNow.AddDays(days), null, null).write());
        Func<bool> routesCleared = startSite();
        Assert.IsFalse(routesCleared());
        waitForCheck();
        Assert.IsFalse(routesCleared());
        Assert.IsTrue(new CacheClearMarker(folder, () => DateTime.UtcNow.AddDays(days), null, null).write());
        waitForCheck();
        Assert.IsTrue(routesCleared(), "a new clear is seen whatever its date is");
    }
    //
    [TestMethod]
    public void unknownAddress_withAnUnreadableMarker_isNotCheckedAgain() {
        Directory.CreateDirectory(pathFilename);
        Func<bool> routesCleared = startSite();
        Assert.IsFalse(routesCleared());
        waitForCheck();
        Assert.IsFalse(routesCleared());
    }
    //
    [TestMethod]
    public void unknownAddress_withRemoteCacheOrAnUnknownRouteDate_isNotCheckedAgain() {
        Func<bool> remote = startSite(enableRemoteCache: true);
        Func<bool> unknown = createClearedCheck(createCore(), DateTime.MinValue);
        Assert.IsTrue(otherProcess.write());
        waitForCheck();
        Assert.IsFalse(remote());
        Assert.IsFalse(unknown());
    }
    //
    // ==================================================================================================== other clears
    //
    [TestMethod]
    public void cacheRuntimeClear_doesNotWriteTheMarker() {
        CoreController core = createCore();
        core.cacheRuntime.clear();
        core.cache.invalidate("key");
        core.cache.invalidateTableDependencyKey("ccmembers");
        Assert.IsFalse(System.IO.File.Exists(pathFilename));
    }
    //
    // ==================================================================================================== criterion 7
    //
    [TestMethod]
    public void withRemoteCache_theMarkerIsNotWrittenAndNotRead() {
        CoreController core = createCore(enableRemoteCache: true);
        core.cache.storeObject("key", "value");
        core.cache.invalidateAll();
        using (core.cache.beginInstall()) { core.cache.invalidateAll(); }
        Assert.IsFalse(System.IO.File.Exists(pathFilename));
        //
        core.cache.storeObject("key", "value");
        Assert.IsTrue(otherProcess.write());
        waitForCheck();
        Assert.AreEqual("value", core.cache.getText("key"));
        Assert.AreEqual("value", createCore(enableRemoteCache: true).cache.getText("key"));
    }
    //
    // ==================================================================================================== criterion 8
    //
    [TestMethod]
    public void withoutTheFolder_cacheAndInstallStillWork() {
        CoreController core = createCore();
        Directory.Delete(folder, true);
        core.cache.storeObject("key", "value");
        Assert.AreEqual("value", core.cache.getText("key"));
        using (core.cache.beginInstall()) { core.cache.invalidateAll(); }
        Assert.AreEqual("", core.cache.getText("key"));
        core.cache.storeObject("key", "value");
        waitForCheck();
        Assert.AreEqual("value", core.cache.getText("key"));
    }
}
