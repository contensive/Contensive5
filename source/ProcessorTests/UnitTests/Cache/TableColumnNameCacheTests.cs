using Contensive.Processor.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Contensive.Processor.Tests.UnitTests.Cache;
//
//====================================================================================================
/// <summary>
/// Job 20261227-contensive5-cache-performance-test, fix A. Uses the TableColumnNameCache class on its own (linked source).
/// Needs no app, database or configuration.
/// </summary>
[TestClass()]
public class TableColumnNameCacheTests {
    //
    private TimeSpan now = TimeSpan.Zero;
    private int loads;
    //
    private TableColumnNameCache createCache() => new(TimeSpan.FromSeconds(60), () => now);
    //
    private Func<IEnumerable<string>> load(params string[] names) => () => { loads++; return names; };
    //
    [TestMethod]
    public void secondRead_usesCache_ignoresCase() {
        TableColumnNameCache cache = createCache();
        cache.get("app", "ccMembers", 0, load("id", "name"));
        HashSet<string> result = cache.get("APP", "CCMEMBERS", 0, load("other"));
        Assert.AreEqual(1, loads);
        Assert.IsTrue(result.Contains("NAME"));
        Assert.AreEqual(2, result.Count);
    }
    //
    [TestMethod]
    public void entry_expires() {
        TableColumnNameCache cache = createCache();
        cache.get("app", "t", 0, load("id"));
        now = TimeSpan.FromSeconds(59);
        cache.get("app", "t", 0, load("id"));
        Assert.AreEqual(1, loads);
        now = TimeSpan.FromSeconds(60);
        Assert.IsTrue(cache.get("app", "t", 0, load("id", "added")).Contains("added"));
        Assert.AreEqual(2, loads);
    }
    //
    // -- another process installed a collection and called invalidateAll, which moves the stamp
    [TestMethod]
    public void newStamp_readsAgain() {
        TableColumnNameCache cache = createCache();
        cache.get("app", "t", 1, load("id"));
        cache.get("app", "t", 1, load("id"));
        Assert.AreEqual(1, loads);
        Assert.IsTrue(cache.get("app", "t", 2, load("id", "added")).Contains("added"));
        Assert.IsTrue(cache.get("app", "t", 2, load("wrong")).Contains("added"));
        Assert.AreEqual(2, loads);
    }
    //
    [TestMethod]
    public void apps_areSeparate_clearAffectsOnlyThatApp() {
        TableColumnNameCache cache = createCache();
        cache.get("a", "t", 0, load("fromA"));
        Assert.IsTrue(cache.get("b", "t", 0, load("fromB")).Contains("fromB"));
        cache.clearApp("a");
        Assert.IsTrue(cache.get("a", "t", 0, load("reloaded")).Contains("reloaded"));
        Assert.IsTrue(cache.get("b", "t", 0, load("wrong")).Contains("fromB"));
        Assert.AreEqual(3, loads);
    }
    //
    [TestMethod]
    public void missingTable_isNotCached() {
        TableColumnNameCache cache = createCache();
        Assert.AreEqual(0, cache.get("app", "t", 0, load()).Count);
        Assert.AreEqual(0, cache.get("app", "t", 0, () => null).Count);
        Assert.IsTrue(cache.get("app", "t", 0, load("id")).Contains("id"));
    }
    //
    [TestMethod]
    public void callerChanges_doNotReachCache() {
        TableColumnNameCache cache = createCache();
        cache.get("app", "t", 0, load("id")).Add("fromLoad");
        cache.get("app", "t", 0, load("id")).Add("fromHit");
        HashSet<string> result = cache.get("app", "t", 0, load("id"));
        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(1, loads);
    }
    //
    [TestMethod]
    public void clearDuringLoad_resultIsNotStored() {
        TableColumnNameCache cache = createCache();
        HashSet<string> stale = cache.get("app", "t", 0, () => { cache.clearApp("app"); return new[] { "id" }; });
        Assert.AreEqual(1, stale.Count);
        Assert.IsTrue(cache.get("app", "t", 0, load("id", "added")).Contains("added"));
    }
    //
    [TestMethod]
    public void failedLoad_throws_andIsNotStored() {
        TableColumnNameCache cache = createCache();
        Assert.ThrowsException<InvalidOperationException>(() => cache.get("app", "t", 0, () => throw new InvalidOperationException()));
        Assert.IsTrue(cache.get("app", "t", 0, load("id")).Contains("id"));
    }
    //
    [TestMethod]
    public void parallelReadsAndClears_neverReturnWrongData() {
        TableColumnNameCache cache = createCache();
        Parallel.For(0, 5000, i => {
            string table = $"t{i % 7}";
            if (i % 11 == 0) { cache.clearApp("app"); }
            HashSet<string> result = cache.get("app", table, 0, () => new[] { "id", table });
            if (result.Count != 2 || !result.Contains(table)) { throw new InvalidOperationException($"wrong columns for {table}"); }
        });
    }
    //
    [TestMethod]
    [DataRow("ALTER TABLE ccmembers ADD x int", true)]
    [DataRow("alter  table\r\n[ccmembers] drop column [x];", true)]
    [DataRow("Create Table t(ID int)", true)]
    [DataRow("DROP TABLE t", true)]
    [DataRow("create view v as select id from t", true)]
    [DataRow("alter view v as select id from t", true)]
    [DataRow("CREATE OR ALTER  VIEW v as select id from t", true)]
    [DataRow("drop view v", true)]
    [DataRow("select viewings from ccviewings", false)]
    [DataRow("sp_rename 't.a', 'b', 'COLUMN';", true)]
    [DataRow("if not exists (select 1) begin alter table t add x int end", true)]
    [DataRow("select id,name from ccTables where (active>0)", false)]
    [DataRow("update ccmembers set name='a' where id=1", false)]
    [DataRow("CREATE INDEX [i] ON [t]( name );", false)]
    [DataRow("", false)]
    [DataRow(null, false)]
    public void isSchemaChange(string sql, bool expected) {
        Assert.AreEqual(expected, TableColumnNameCache.isSchemaChange(sql));
    }
}
