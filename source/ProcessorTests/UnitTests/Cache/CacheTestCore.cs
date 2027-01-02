using Contensive.BaseClasses;
using Contensive.Processor.Controllers;
using Contensive.Processor.Models.Domain;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Data;
using System.Reflection;
using System.Runtime.Serialization;

namespace Contensive.Processor.Tests.UnitTests.Cache;
//
//====================================================================================================
/// <summary>
/// Job 20270101-contensive5-cache-after-install. A core for cache tests that needs no app, database or configuration.
/// It is created without its constructor and has only a server and an app configuration.
/// </summary>
internal static class CacheTestCore {
    //
    internal static CoreController create(string appName, string folder, bool enableRemoteCache = false) {
        var core = createUninitialized<CoreController>();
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
    /// <summary>
    /// A core with a cp, so database models can be read from fake data.
    /// </summary>
    internal static CoreController create(string appName, string folder, Func<string, DataTable> query) {
        CoreController core = create(appName, folder);
        var cp = createUninitialized<CPClass>();
        cp.core = core;
        typeof(CoreController).GetProperty("cpParent", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(core, cp);
        //
        // -- the route map uses this one. Without a value it is saved in the database
        typeof(SitePropertyController).GetField("_ServerPageDefault_local", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(core.siteProperties, "default.aspx");
        typeof(CPClass).GetField("_dbObj", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(cp, new FakeDb(cp, query));
        return core;
    }
    //
    private static T createUninitialized<T>() {
#pragma warning disable SYSLIB0050 // no replacement that also exists in net48
        var result = (T)FormatterServices.GetUninitializedObject(typeof(T));
#pragma warning restore SYSLIB0050
        // -- no finalizer, the object was never constructed
        GC.SuppressFinalize(result);
        return result;
    }
    //
    /// <summary>
    /// cp.Db without a database. Every select calls a method of the test.
    /// </summary>
    private sealed class FakeDb : CPDbClass {
        private readonly Func<string, DataTable> query;
        public FakeDb(CPClass cp, Func<string, DataTable> query) : base(cp, "") { this.query = query; }
        public override DataTable ExecuteQuery(string sql) => query(sql) ?? new DataTable();
        public override DataTable ExecuteQuery(string sql, int startRecord, int maxRecords) => query(sql) ?? new DataTable();
        public override HashSet<string> GetTableColumnNames(string tableName) => new();
        public override void Update(string tableName, string criteria, NameValueCollection sqlList) { }
    }
}
