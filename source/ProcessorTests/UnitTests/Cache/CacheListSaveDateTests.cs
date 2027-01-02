using Contensive.Processor.Controllers;
using Contensive.Processor.Models.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Contensive.Processor.Tests.UnitTests.Cache;
//
//====================================================================================================
/// <summary>
/// Job 20270101-contensive5-cache-after-install. The lists in CacheRuntimeController and the route map, with fake data instead of a database:
/// a list read before a clear is not used after it, and a list is not stored already invalid because building it saved a record.
/// </summary>
[TestClass()]
public class CacheListSaveDateTests {
    //
    private const string addonTable = "ccaggregatefunctions";
    private const string linkAliasTable = "cclinkaliases";
    //
    private string folder;
    private string appName;
    //
    /// <summary>called for every select</summary>
    private Action<string> onQuery;
    /// <summary>name and guid of each addon in the fake database, every addon is a remote method</summary>
    private readonly List<(string name, string guid)> addons = new();
    private int addonReads;
    //
    [TestInitialize]
    public void init() {
        appName = $"cacheList{Guid.NewGuid():N}";
        folder = Path.Combine(Path.GetTempPath(), appName);
        Directory.CreateDirectory(folder);
        onQuery = null;
        addons.Clear();
        addons.Add(("firstMethod", "{first}"));
        addonReads = 0;
    }
    //
    [TestCleanup]
    public void cleanup() {
        if (Directory.Exists(folder)) { Directory.Delete(folder, true); }
    }
    //
    private CoreController createCore() => CacheTestCore.create(appName, folder, query);
    //
    /// <summary>a core that makes no query, for a clear while a list is read</summary>
    private CoreController createOtherCore() => CacheTestCore.create(appName, folder);
    //
    private DataTable query(string sql) {
        onQuery?.Invoke(sql);
        var result = new DataTable();
        if (sql.IndexOf($" from {addonTable} ", StringComparison.OrdinalIgnoreCase) < 0) { return result; }
        addonReads++;
        result.Columns.Add("id", typeof(int));
        result.Columns.Add("name", typeof(string));
        result.Columns.Add("ccguid", typeof(string));
        result.Columns.Add("remoteMethod", typeof(int));
        for (int i = 0; i < addons.Count; i++) { result.Rows.Add(i + 1, addons[i].name, addons[i].guid, 1); }
        return result;
    }
    //
    private bool isCached(string key) {
        object[] arguments = { CacheTestKey.create(createCore(), key), null };
        return (bool)typeof(CacheController).GetMethod("tryGetCacheDocument").MakeGenericMethod(typeof(object)).Invoke(createCore().cache, arguments);
    }
    //
    private static class CacheTestKey {
        internal static CacheKeyHashClass create(CoreController core, string key) => core.cache.createKeyHashList(new List<string> { key })[0];
    }
    //
    private static readonly Dictionary<string, Action<CoreController>> lists = new() {
        { "addonCache", core => _ = core.cacheRuntime.addonCache },
        { "layoutDict", core => _ = core.cacheRuntime.layoutNameDict },
        { "LinkAliasStore", core => _ = core.cacheRuntime.linkAliasNameDict },
        { "ContentStore", core => _ = core.cacheRuntime.ContentNameDict },
        { RouteMapModel.cacheNameRouteMap, core => _ = core.routeMap }
    };
    //
    // ==================================================================================================== criterion 4
    //
    [TestMethod]
    [DataRow("addonCache")]
    [DataRow("layoutDict")]
    [DataRow("LinkAliasStore")]
    [DataRow("ContentStore")]
    [DataRow("routeMap")]
    public void list_isNotKept_ifTheCacheIsClearedWhileItIsRead(string list) {
        string key = (list == "routeMap") ? RouteMapModel.cacheNameRouteMap : list;
        CoreController core = createCore();
        onQuery = _ => createOtherCore().cache.invalidateAll();
        lists[key](core);
        onQuery = null;
        Assert.IsFalse(isCached(key), "the list was read before the clear");
        lists[key](createCore());
        Assert.IsTrue(isCached(key), "the next request reads it again, and that one is kept");
    }
    //
    [TestMethod]
    public void routeMap_isNotBuiltFromAListReadBeforeTheClear() {
        CoreController core = createCore();
        Assert.AreEqual(1, core.cacheRuntime.addonCache.getRemoteMethodAddonList().Count);
        //
        // -- another process installs an addon
        addons.Add(("secondMethod", "{second}"));
        createOtherCore().cache.invalidateAll();
        _ = core.routeMap;
        CoreController next = createCore();
        Assert.IsTrue(next.routeMap.routeDictionary.ContainsKey("secondmethod"), string.Join(",", next.routeMap.routeDictionary.Keys));
    }
    //
    [TestMethod]
    [DataRow("left join ccLinkAliases")] // verifyPageUrl
    [DataRow(" from ccLinkAliases ")]
    public void routeMap_keepsTheRemoteMethods_ifTheLinkAliasesCannotBeRead(string failingSql) {
        int failed = 0;
        onQuery = sql => {
            if (sql.IndexOf(failingSql, StringComparison.OrdinalIgnoreCase) < 0) { return; }
            failed++;
            throw new InvalidOperationException("the database does not answer");
        };
        CoreController core = createCore();
        Assert.IsTrue(core.routeMap.routeDictionary.ContainsKey("firstmethod"), string.Join(",", core.routeMap.routeDictionary.Keys));
        Assert.AreEqual(1, failed, "the same request does not try it again");
        Assert.IsFalse(isCached(RouteMapModel.cacheNameRouteMap), "a route map without link aliases must not be kept");
        onQuery = null;
        Assert.IsTrue(createCore().routeMap.routeDictionary.ContainsKey("firstmethod"));
        Assert.IsTrue(isCached(RouteMapModel.cacheNameRouteMap));
    }
    //
    // ==================================================================================================== building a list saves a record
    //
    [TestMethod]
    public void routeMap_isKept_ifLoadingTheLinkAliasesSavesOne() {
        CoreController core = createCore();
        //
        // -- the addon list is older than the new link alias
        _ = core.cacheRuntime.addonCache;
        int saved = 0;
        onQuery = sql => {
            //
            // -- PageContentModel.verifyPageUrl looks for pages without link alias. Saving one clears the table key
            if ((sql.IndexOf("left join ccLinkAliases", StringComparison.OrdinalIgnoreCase) < 0) || (saved > 0)) { return; }
            saved++;
            createOtherCore().cache.invalidateTableDependencyKey(linkAliasTable);
        };
        DateTime dateCreated = core.routeMap.dateCreated;
        Assert.AreEqual(1, saved);
        Assert.AreEqual(dateCreated, createCore().routeMap.dateCreated, "an ASP.NET site restarts each time this date changes");
    }
    //
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void addonListAndRouteMap_areKept_ifAnAddonWithoutGuidIsRepaired(bool buildRouteMap) {
        addons.Add(("noGuid", ""));
        onQuery = sql => {
            //
            // -- the repaired record is in the database at the second read
            if (addonReads == 1) { addons[1] = ("noGuid", "{repaired}"); }
        };
        CoreController core = createCore();
        if (buildRouteMap) { _ = core.routeMap; } else { _ = core.cacheRuntime.addonCache; }
        Assert.AreEqual(2, addonReads, "the list is read again after the repair");
        Assert.IsTrue(isCached("addonCache"));
        DateTime dateCreated = core.routeMap.dateCreated;
        Assert.AreEqual(dateCreated, createCore().routeMap.dateCreated);
        Assert.AreEqual(2, addonReads);
    }
    //
    [TestMethod]
    public void addonList_isReadOnce_ifNothingIsSaved() {
        _ = createCore().routeMap;
        _ = createCore().routeMap;
        Assert.AreEqual(1, addonReads);
    }
    //
    // ==================================================================================================== the check for an address the iis site does not know
    //
    [TestMethod]
    public void routeMap_knowsThatItWasCleared() {
        CoreController core = createCore();
        Func<bool> routesCleared = core.routeMap.createClearedCheck(core);
        Assert.IsFalse(routesCleared());
        createOtherCore().cache.invalidateAll();
        Assert.IsTrue(routesCleared());
        //
        // -- default.aspx then always gets another route map, so it restarts the site
        CoreController next = createCore();
        Assert.AreNotEqual(core.routeMap.dateCreated, next.routeMap.dateCreated);
        Assert.IsFalse(next.routeMap.createClearedCheck(next)());
    }
    //
    [TestMethod]
    public void contentMetadata_isStoredWithTheDateBeforeTheRead() {
        CoreController core = createCore();
        DateTime saveDate = core.dateTimeNowMonotonic;
        createOtherCore().cache.invalidateAll();
        ContentMetadataModel.setCache(core, 1, new ContentMetadataModel(), saveDate);
        Assert.IsNull(ContentMetadataModel.getCache(createCore(), 1));
        ContentMetadataModel.setCache(core, 1, new ContentMetadataModel(), core.dateTimeNowMonotonic);
        Assert.IsNotNull(ContentMetadataModel.getCache(createCore(), 1));
        //
        // -- the old signature
        createOtherCore().cache.invalidateAll();
        ContentMetadataModel.setCache(core, 1, new ContentMetadataModel());
        Assert.IsNotNull(ContentMetadataModel.getCache(createCore(), 1));
    }
}
