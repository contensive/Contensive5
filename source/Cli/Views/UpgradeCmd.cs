
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Contensive.Processor;
using Contensive.Processor.Controllers;
using Contensive.Processor.Controllers.Build;
using Contensive.Processor.Models.Domain;

namespace Contensive.CLI {
    static class UpgradeCmd {
        //
        // ====================================================================================================
        /// <summary>
        /// help text for this command
        /// </summary>
        internal static readonly string  helpText = ""
            + Environment.NewLine
            + Environment.NewLine + "--upgrade (-u)"
            + Environment.NewLine + "    upgrade all applications, or just one if specified with -a"
            + "";
        //
        // ====================================================================================================
        /// <summary>
        /// Upgrade a single or all apps, optionally forcing full install to include up-to-date collections (to fix broken collection addons)
        /// </summary>
        /// <param name="appName"></param>
        /// <param name="repair">if true, install base dependencies, reset critical site properties and reinstall all library collections.</param>
        public static void execute(Contensive.Processor.CPClass cp, string appName, bool repair) {
            //
            // -- verify program files folder
            string currentPath = System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (!currentPath.EndsWith("\\")) {
                currentPath += "\\";
            }
            if (!cp.core.serverConfig.programFilesPath.Equals(currentPath)) {
                cp.core.serverConfig.programFilesPath = currentPath;
                cp.core.serverConfig.save(cp.core);
            }
            var allErrors = new List<string>();
            if (!string.IsNullOrEmpty(appName)) {
                //
                // -- upgrade app
                using CPClass upgradeApp = new Contensive.Processor.CPClass(appName);
                if (upgradeApp.GetAppConfig().enabled) {
                    using (upgradeApp.core.cache.beginInstall()) {
                        var errors = BuildController.upgrade(upgradeApp.core, false, repair);
                        if (errors.Count > 0) {
                            foreach (string error in errors) {
                                allErrors.Add($"[{appName}] {error}");
                            }
                        }
                        upgradeApp.Cache.InvalidateAll();
                    }
                    recycleApp(upgradeApp);
                }
            } else {
                //
                // -- upgrade all apps
                foreach (var kvp in cp.core.serverConfig.apps) {
                    using CPClass upgradeApp = new CPClass(kvp.Key);
                    if (upgradeApp.GetAppConfig().enabled) {
                        using (upgradeApp.core.cache.beginInstall()) {
                            var errors = BuildController.upgrade(upgradeApp.core, false, repair);
                            if (errors.Count > 0) {
                                foreach (string error in errors) {
                                    allErrors.Add($"[{kvp.Key}] {error}");
                                }
                            }
                            upgradeApp.Cache.InvalidateAll();
                        }
                        recycleApp(upgradeApp);
                    }
                }
            }
            //
            // -- display accumulated installation errors
            displayInstallationErrors(allErrors);
            //
            // -- check for Core apps with overlapping application/static file paths
            checkWebrootMigration(cp, appName);
            //
            // -- run compatibility scan after upgrade
            CompatibilityCmd.execute(cp, appName);
            //
            // -- check for orphan collections in Collections.xml with no matching database record
            checkOrphanCollections(cp, appName);
            //
            // -- check WebRewrite.config for missing path traversal block rule
            checkWebRewritePathTraversalRule(cp, appName);
            //
            // -- suggest local Redis if using in-process memory cache
            if (cp.core.serverConfig.enableLocalMemoryCache && !cp.core.serverConfig.enableRemoteCache) {
                Console.WriteLine();
                Console.WriteLine("  TIP: For a higher-performing local cache that survives iisreset and is shared across processes, install Memurai (free Redis for Windows) from https://www.memurai.com and enable remote cache with endpoint 127.0.0.1:6379.");
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Check if any Core WebApi apps have application binaries and static files in the same folder.
        /// If so, warn the user and offer migration options.
        /// </summary>
        private static void checkWebrootMigration(CPClass cp, string appName) {
            void checkApp(string name) {
                if (!cp.core.serverConfig.apps.ContainsKey(name)) { return; }
                var appConfig = (AppConfigModel)cp.core.serverConfig.apps[name];
                if (!appConfig.enabled) { return; }
                //
                // -- skip if localAppPath is already set (already migrated)
                if (!string.IsNullOrEmpty(appConfig.localAppPath)) { return; }
                //
                // -- skip Framework apps (they have default.aspx in the www root)
                if (File.Exists(Path.Combine(appConfig.localWwwPath, "default.aspx"))) { return; }
                //
                // -- skip if WebApi.dll is not in localWwwPath (not a Core app or already separated)
                if (!File.Exists(Path.Combine(appConfig.localWwwPath, "WebApi.dll"))) { return; }
                //
                // -- Core app with overlapping paths detected
                Console.WriteLine();
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"  WARNING: Application [{name}] has application binaries and static files");
                Console.WriteLine($"  in the same folder [{appConfig.localWwwPath}].");
                Console.ResetColor();
                Console.WriteLine();
                Console.WriteLine("  Option 1 (recommended): Separate them by running:");
                Console.WriteLine($"    cc -a {name} --migratewebroot");
                Console.WriteLine();
                Console.WriteLine("  Option 2: Keep the current layout by setting WebRootPath in appsettings.json:");
                Console.WriteLine($"    {appConfig.localWwwPath}appsettings.json");
                Console.WriteLine($"    \"Contensive\": {{ \"WebRootPath\": \".\" }}");
                Console.WriteLine();
            }
            if (!string.IsNullOrEmpty(appName)) {
                checkApp(appName);
            } else {
                foreach (var kvp in cp.core.serverConfig.apps) {
                    checkApp(kvp.Key);
                }
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Check for collections in the Collections.xml file that do not have a matching record
        /// in the ccAddonCollections database table. These are orphan entries that should be removed.
        /// </summary>
        private static void checkOrphanCollections(CPClass cp, string appName) {
            void checkApp(string name) {
                try {
                    using CPClass checkCp = new CPClass(name);
                    if (!checkCp.GetAppConfig().enabled) { return; }
                    var orphans = OrphanCollectionScanner.ScanForOrphans(checkCp.core);
                    if (orphans.Count == 0) { return; }
                    Console.WriteLine();
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine($"  WARNING: {orphans.Count} collection(s) in Collections.xml have no matching record in the database [{name}]:");
                    Console.ResetColor();
                    foreach (var orphan in orphans) {
                        Console.WriteLine($"    Collection: {orphan.CollectionName}");
                        Console.WriteLine($"    GUID:       {orphan.CollectionGuid}");
                        if (!string.IsNullOrEmpty(orphan.FolderPath)) {
                            Console.WriteLine($"    Folder:     {orphan.FolderPath}");
                        }
                        Console.WriteLine();
                    }
                    //
                    // -- remove orphan entries from Collections.xml and delete their folders
                    OrphanCollectionScanner.RemoveOrphans(checkCp.core, orphans);
                    Console.WriteLine($"  Removed {orphans.Count} orphan collection(s) from Collections.xml and deleted their folders.");
                } catch (Exception ex) {
                    Console.WriteLine($"  Error checking orphan collections for [{name}]: {ex.Message}");
                }
            }
            if (!string.IsNullOrEmpty(appName)) {
                checkApp(appName);
            } else {
                foreach (var kvp in cp.core.serverConfig.apps) {
                    checkApp(kvp.Key);
                }
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Recycle the IIS app pool for an application so the web process drops its in-memory
        /// caches (addonCache, routeMap, etc.) and rebuilds them from the freshly-invalidated
        /// distributed cache.  Without this, the worker process may serve stale cached data
        /// until the next manual app pool recycle or iisreset.
        /// </summary>
        private static void recycleApp(CPClass upgradeApp) {
            try {
                upgradeApp.core.webServer.recycle();
                Console.WriteLine($"  IIS app pool recycled for [{upgradeApp.GetAppConfig().name}]");
            } catch (Exception ex) {
                Console.WriteLine($"  NOTE: Could not recycle IIS app pool for [{upgradeApp.GetAppConfig().name}]: {ex.Message}");
                Console.WriteLine("  You may need to manually recycle the app pool or run iisreset.");
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Check if WebRewrite.config is missing the BlockPathTraversal rewrite rule.
        /// The sample file is updated on each upgrade but WebRewrite.config is only created from
        /// the sample on first install. Existing sites need a manual update.
        /// </summary>
        private static void checkWebRewritePathTraversalRule(CPClass cp, string appName) {
            void checkApp(string name) {
                try {
                    if (!cp.core.serverConfig.apps.ContainsKey(name)) { return; }
                    var appConfig = (AppConfigModel)cp.core.serverConfig.apps[name];
                    if (!appConfig.enabled) { return; }
                    string webRewritePath = Path.Combine(appConfig.localWwwPath, "WebRewrite.config");
                    if (!File.Exists(webRewritePath)) { return; }
                    string content = File.ReadAllText(webRewritePath);
                    if (content.Contains("BlockPathTraversal")) { return; }
                    Console.WriteLine();
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine($"  TIP [{name}]: WebRewrite.config is missing the BlockPathTraversal rule.");
                    Console.ResetColor();
                    Console.WriteLine("  Bots sending URLs with \"..\" cause ASP.NET routing errors.");
                    Console.WriteLine("  Add this rule to WebRewrite.config (inside <rules>, before other rules):");
                    Console.WriteLine();
                    Console.WriteLine("    <rule name=\"BlockPathTraversal\" stopProcessing=\"true\">");
                    Console.WriteLine("      <match url=\".*\" />");
                    Console.WriteLine("      <conditions>");
                    Console.WriteLine("        <add input=\"{REQUEST_URI}\" pattern=\"\\.\\.\" />");
                    Console.WriteLine("      </conditions>");
                    Console.WriteLine("      <action type=\"AbortRequest\" />");
                    Console.WriteLine("    </rule>");
                    Console.WriteLine();
                    Console.WriteLine($"  See WebRewrite-Sample.config in [{appConfig.localWwwPath}] for reference.");
                } catch (Exception ex) {
                    Console.WriteLine($"  Error checking WebRewrite.config for [{name}]: {ex.Message}");
                }
            }
            if (!string.IsNullOrEmpty(appName)) {
                checkApp(appName);
            } else {
                foreach (var kvp in cp.core.serverConfig.apps) {
                    checkApp(kvp.Key);
                }
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Display accumulated installation errors/warnings to the console.
        /// Called after upgrade or install to surface any issues that occurred during collection installation.
        /// </summary>
        internal static void displayInstallationErrors(List<string> errors) {
            if (errors == null || errors.Count == 0) { return; }
            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"  INSTALLATION WARNINGS ({errors.Count} issue(s)):");
            Console.ResetColor();
            foreach (string error in errors) {
                if (error.Contains("DATA MIGRATION STOPPED")) { Console.ForegroundColor = ConsoleColor.Red; }
                Console.WriteLine($"    {error}");
                Console.ResetColor();
            }
            Console.WriteLine();
        }
    }
}
