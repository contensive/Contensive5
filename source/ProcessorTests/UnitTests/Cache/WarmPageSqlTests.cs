using Contensive.Models.Db;
using Contensive.Processor.Controllers;
using Contensive.Processor.Models.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using static Contensive.Processor.Tests.TestConstants;

namespace Contensive.Processor.Tests.UnitTests.Cache;
//
//====================================================================================================
/// <summary>
/// Job 20261227-contensive5-cache-performance-test, fixes A, B and C against a database.
/// These need the test app and write to its database (a temporary table, domain, template rule and collection). Do not run them on a server where the test app is a live site.
/// </summary>
[TestClass()]
[TestCategory("Integration")]
public class WarmPageSqlTests {
    //
    // -- A: a column added or dropped in this process is seen at once, also by another core
    [TestMethod]
    public void columnNames_followSchemaChanges() {
        string tableName = $"zzColumnTest{Guid.NewGuid():N}";
        using CPClass cp = new(testAppName);
        using CPClass cpOther = new(testAppName);
        Assert.AreEqual(0, cp.Db.GetTableColumnNames(tableName).Count);
        cp.Db.ExecuteNonQuery($"create table {tableName}(id int)");
        try {
            Assert.IsFalse(cpOther.Db.GetTableColumnNames(tableName).Contains("added"));
            cp.Db.ExecuteNonQuery($"alter table {tableName} add added int");
            Assert.IsTrue(cp.Db.GetTableColumnNames(tableName).Contains("added"));
            Assert.IsTrue(cpOther.Db.GetTableColumnNames(tableName).Contains("added"));
            cp.Db.ExecuteNonQuery($"alter table {tableName} drop column added");
            Assert.IsFalse(cpOther.Db.GetTableColumnNames(tableName).Contains("added"));
        } finally {
            cp.Db.ExecuteNonQuery($"drop table {tableName}");
        }
        Assert.AreEqual(0, cpOther.Db.GetTableColumnNames(tableName).Count);
    }
    //
    // -- A: a second core reads the columns without sql
    [TestMethod]
    public void columnNames_secondCore_usesNoSql() {
        using CPClass cp = new(testAppName);
        using CPClass cpOther = new(testAppName);
        var expected = cp.Db.GetTableColumnNames("ccmembers");
        cpOther.core.profiler = new RenderProfilerController();
        var actual = cpOther.Db.GetTableColumnNames("ccmembers");
        Assert.AreEqual(0, cpOther.core.profiler.sqlCount);
        Assert.IsTrue(expected.SetEquals(actual));
    }
    //
    // -- B: the domain's template rules are read once per document, and the link does not change
    [TestMethod]
    public void getPageLink_readsTemplateRulesOnce() {
        using CPClass cp = new(testAppName);
        DomainModel domain = DbBaseModel.addDefault<DomainModel>(cp);
        TemplateDomainRuleModel rule = DbBaseModel.addDefault<TemplateDomainRuleModel>(cp);
        try {
            rule.domainId = domain.id;
            rule.templateId = 0;
            rule.save(cp);
            cp.core.domain.id = domain.id;
            string first = PageManagerController.getPageLink(cp.core, 1, "", true, false);
            cp.core.profiler = new RenderProfilerController();
            string second = PageManagerController.getPageLink(cp.core, 1, "", true, false);
            long repeatSql = cp.core.profiler.sqlCount;
            //
            // -- the same link in a new document has to read the rules again
            using CPClass cpNew = new(testAppName);
            cpNew.core.domain.id = domain.id;
            Assert.AreEqual(first, PageManagerController.getPageLink(cpNew.core, 1, "", true, false));
            Assert.AreEqual(first, second);
            Assert.AreEqual(0, repeatSql);
        } finally {
            DbBaseModel.delete<TemplateDomainRuleModel>(cp, rule.id);
            DbBaseModel.delete<DomainModel>(cp, domain.id);
        }
    }
    //
    // -- C: the collection comes from the cached list, matches the record, and follows changes
    [TestMethod]
    public void addonCollection_cached_andFollowsChanges() {
        using CPClass cp = new(testAppName);
        Assert.IsNull(cp.core.cacheRuntime.getAddonCollectionForExecution(0));
        AddonCollectionModel collection = DbBaseModel.addDefault<AddonCollectionModel>(cp);
        try {
            collection.name = $"warm page test {collection.id}";
            collection.save(cp);
            using (CPClass cpRead = new(testAppName)) {
                AddonCollectionModel first = cpRead.core.cacheRuntime.getAddonCollectionForExecution(collection.id);
                Assert.AreEqual(collection.name, first.name);
                Assert.AreEqual(collection.ccguid, first.ccguid);
                cpRead.core.profiler = new RenderProfilerController();
                cpRead.core.cacheRuntime.getAddonCollectionForExecution(collection.id);
                Assert.AreEqual(0, cpRead.core.profiler.sqlCount);
            }
            collection.name = $"warm page test {collection.id} renamed";
            collection.save(cp);
            using (CPClass cpRead = new(testAppName)) {
                Assert.AreEqual(collection.name, cpRead.core.cacheRuntime.getAddonCollectionForExecution(collection.id).name);
            }
        } finally {
            DbBaseModel.delete<AddonCollectionModel>(cp, collection.id);
        }
        using CPClass cpAfter = new(testAppName);
        Assert.IsNull(cpAfter.core.cacheRuntime.getAddonCollectionForExecution(collection.id));
    }
    //
    // -- A: columns changed outside DbController (another process) are seen after invalidateAll
    [TestMethod]
    public void columnNames_followInvalidateAll() {
        string tableName = $"zzColumnTest{Guid.NewGuid():N}";
        using CPClass cp = new(testAppName);
        cp.Db.ExecuteNonQuery($"create table {tableName}(id int)");
        try {
            Assert.IsFalse(cp.Db.GetTableColumnNames(tableName).Contains("added"));
            //
            // -- the statement text hides the change from DbController, as if another process made it
            cp.Db.ExecuteNonQuery($"exec('alter ta'+'ble {tableName} add added int')");
            Assert.IsFalse(cp.Db.GetTableColumnNames(tableName).Contains("added"));
            cp.core.cache.invalidateAll();
            using CPClass cpAfter = new(testAppName);
            Assert.IsTrue(cpAfter.Db.GetTableColumnNames(tableName).Contains("added"));
        } finally {
            cp.Db.ExecuteNonQuery($"drop table {tableName}");
        }
    }
    //
    // -- C: a collection deleted through cp.Content or a content set is not executed from the cached list
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void addonCollection_deletedByContentApi_isNotFound(bool useContentDelete) {
        using CPClass cp = new(testAppName);
        AddonCollectionModel collection = DbBaseModel.addDefault<AddonCollectionModel>(cp);
        try {
            collection.name = $"warm page delete test {collection.id}";
            collection.save(cp);
            using (CPClass cpRead = new(testAppName)) {
                Assert.IsNotNull(cpRead.core.cacheRuntime.getAddonCollectionForExecution(collection.id));
            }
            if (useContentDelete) {
                cp.Content.Delete("Add-on Collections", $"id={collection.id}");
            } else {
                using var cs = cp.CSNew();
                Assert.IsTrue(cs.Open("Add-on Collections", $"id={collection.id}"));
                cs.Delete();
            }
            using CPClass cpAfter = new(testAppName);
            Assert.IsNull(cpAfter.core.cacheRuntime.getAddonCollectionForExecution(collection.id));
        } finally {
            DbBaseModel.delete<AddonCollectionModel>(cp, collection.id);
        }
    }
    //
    // -- C: a collection list that was read before a change is not used, even if it is stored after the change
    [TestMethod]
    public void storeObject_dependencyChangedDuringRead_isNotUsed() {
        using CPClass cp = new(testAppName);
        string key = $"warmPageTest{Guid.NewGuid():N}";
        string table = $"zzTable{Guid.NewGuid():N}";
        DateTime saveDate = cp.core.dateTimeNowMonotonic;
        cp.core.cache.invalidateTableDependencyKey(table);
        cp.core.cache.storeObject(key, "old", new List<CacheKeyHashClass> { cp.core.cache.createTableDependencyKeyHash(table) }, saveDate);
        Assert.IsNull(cp.core.cache.getObject<string>(key));
        cp.core.cache.storeObject(key, "new", new List<CacheKeyHashClass> { cp.core.cache.createTableDependencyKeyHash(table) }, cp.core.dateTimeNowMonotonic);
        Assert.AreEqual("new", cp.core.cache.getObject<string>(key));
    }
    //
    // -- job 20270101-contensive5-cache-after-install: the addon list was read, then the cache was cleared, then the same request built the route map.
    // -- the old list must not stay in the cache inside a route map with a new date.
    // -- The list is emptied here, so an old list can be recognized and the link aliases of the test app make no difference
    [TestMethod]
    public void routeMap_builtFromAListReadBeforeAClear_isNotUsedByTheNextRequest() {
        using CPClass cp = new(testAppName);
        Assert.IsTrue(cp.core.cacheRuntime.addonCache.remoteMethodIdList.Count > 0, "the base collection has remote methods");
        cp.core.cacheRuntime.addonCache.remoteMethodIdList.Clear();
        using (CPClass cpClear = new(testAppName)) { cpClear.core.cache.invalidateAll(); }
        cp.core.cache.invalidate(RouteMapModel.cacheNameRouteMap);
        _ = cp.core.routeMap;
        using CPClass cpNext = new(testAppName);
        Assert.IsTrue(cpNext.core.routeMap.routeDictionary.Values.Any(x => x.routeType == RouteMapModel.RouteTypeEnum.remoteMethod));
        //
        // -- and that route map is kept
        using CPClass cpLast = new(testAppName);
        Assert.AreEqual(cpNext.core.routeMap.dateCreated, cpLast.core.routeMap.dateCreated);
    }
}
