using Contensive.Models.Db;
using Contensive.Processor.Controllers;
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
}
