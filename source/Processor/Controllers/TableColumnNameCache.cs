using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
//
namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// Process-wide cache of the column names of each database table, by application. Job 20261227-contensive5-cache-performance-test, fix A.
    /// DbBaseModel asks for the column names on every record load, select and save. Without this cache each request read them from Sql Server again for every table it used.
    /// This class has no dependency on CoreController so it can be unit tested on its own (ProcessorTests links this file).
    /// </summary>
    /// <remarks>
    /// Consistency rules:
    /// 1. A schema change made through DbController in this process clears the application's entries after the statement runs.
    /// 2. A schema change made by another process (task service, cli) is seen when the cache-wide invalidation stamp changes. Installs and metadata changes call invalidateAll,
    ///    which moves the stamp for every process of the site: through the remote cache, or through the marker file (CacheClearMarker) with local cache.
    ///    A change that does not call invalidateAll is seen when the entry expires, so entries live a short time.
    /// 3. A read that started before a clear is returned to its caller but is not stored, so it cannot bring back old columns.
    /// 4. A table with no columns (a missing table) is never stored, so a new table is seen at once.
    /// 5. Callers always get their own copy, so a caller that changes its set cannot change the cache.
    /// </remarks>
    internal sealed class TableColumnNameCache {
        //
        /// <summary>
        /// the instance used by DbController
        /// </summary>
        internal static readonly TableColumnNameCache shared = new(TimeSpan.FromSeconds(60), null);
        //
        private sealed class TableEntry {
            public HashSet<string> columnNames;
            public TimeSpan loadedAt;
            public long stamp;
        }
        //
        private sealed class AppEntry {
            public long version;
            public readonly Dictionary<string, TableEntry> tables = new(StringComparer.OrdinalIgnoreCase);
        }
        //
        private readonly object appsLock = new();
        private readonly Dictionary<string, AppEntry> apps = new(StringComparer.OrdinalIgnoreCase);
        private readonly TimeSpan lifetime;
        private readonly Func<TimeSpan> clock;
        //
        private static readonly Regex schemaChange = new(@"\b(?:create|create\s+or\s+alter|alter|drop)\s+(?:table|view)\b|\bsp_rename\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        //
        //====================================================================================================
        /// <summary>
        /// </summary>
        /// <param name="lifetime">how long an entry is used before it is read again</param>
        /// <param name="clock">elapsed time source. Null uses a monotonic timer, tests provide their own</param>
        internal TableColumnNameCache(TimeSpan lifetime, Func<TimeSpan> clock) {
            this.lifetime = lifetime;
            if (clock == null) {
                Stopwatch timer = Stopwatch.StartNew();
                clock = () => timer.Elapsed;
            }
            this.clock = clock;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Return the column names of a table. Calls load if they are not cached. load runs outside the lock.
        /// </summary>
        /// <param name="appName"></param>
        /// <param name="tableName"></param>
        /// <param name="stamp">the current cache-wide invalidation stamp, read before the call. An entry stored with another stamp is not used</param>
        /// <param name="load">reads the column names from the database</param>
        internal HashSet<string> get(string appName, string tableName, long stamp, Func<IEnumerable<string>> load) {
            AppEntry app;
            long version;
            TimeSpan now = clock();
            lock (appsLock) {
                app = getApp(appName);
                if (app.tables.TryGetValue(tableName, out TableEntry entry) && (entry.stamp == stamp) && (now - entry.loadedAt < lifetime)) { return copy(entry.columnNames); }
                version = app.version;
            }
            HashSet<string> columnNames = copy(load());
            if (columnNames.Count == 0) { return columnNames; }
            lock (appsLock) {
                if (app.version == version) { app.tables[tableName] = new TableEntry { columnNames = copy(columnNames), loadedAt = now, stamp = stamp }; }
            }
            return columnNames;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Forget every table of this application
        /// </summary>
        internal void clearApp(string appName) {
            if (string.IsNullOrEmpty(appName)) { return; }
            lock (appsLock) {
                AppEntry app = getApp(appName);
                app.version++;
                app.tables.Clear();
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// True if the sql may change the columns of a table or view. A false positive (the words inside a text value) only costs a reload.
        /// </summary>
        internal static bool isSchemaChange(string sql) => !string.IsNullOrEmpty(sql) && schemaChange.IsMatch(sql);
        //
        private AppEntry getApp(string appName) {
            string key = appName ?? "";
            if (!apps.TryGetValue(key, out AppEntry app)) {
                app = new AppEntry();
                apps.Add(key, app);
            }
            return app;
        }
        //
        private static HashSet<string> copy(IEnumerable<string> names) => new(names ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
    }
}
