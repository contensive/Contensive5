using Contensive.Processor.Controllers;
using Contensive.Processor.Models.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;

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
    private CoreController createCore(bool enableRemoteCache = false) {
#pragma warning disable SYSLIB0050 // no replacement that also exists in net48
        var core = (CoreController)FormatterServices.GetUninitializedObject(typeof(CoreController));
#pragma warning restore SYSLIB0050
        // -- no finalizer, the core was never constructed
        GC.SuppressFinalize(core);
        core.serverConfig = new ServerConfigModel { enableLocalMemoryCache = true, enableLocalFileCache = false, enableRemoteCache = enableRemoteCache, awsElastiCacheConfigurationEndpoint = "" };
        core.appConfig = new AppConfigModel { name = appName, enabled = true, localPrivatePath = folder };
        //
        // -- the constructor sets these, CacheRuntimeController.clear needs them
        foreach (string name in new[] { "metaDataDictionary", "tableSchemaDictionary" }) {
            PropertyInfo property = typeof(CacheRuntimeController).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic);
            property.SetValue(core.cacheRuntime, Activator.CreateInstance(property.PropertyType));
        }
        return core;
    }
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
            using (core.cache.beginInstall()) { throw new InvalidOperationException("install failed"); }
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
        using (core.cache.beginInstall()) { }
        Assert.IsTrue(System.IO.File.Exists(pathFilename));
    }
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
