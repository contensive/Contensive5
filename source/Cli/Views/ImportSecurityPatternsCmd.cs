
using System;
using System.Collections.Generic;
using System.Data;
using System.Net.Http;
using Contensive.Processor;

namespace Contensive.CLI {
    static class ImportSecurityPatternsCmd {
        //
        // ====================================================================================================
        internal static readonly string helpText = ""
            + Environment.NewLine
            + Environment.NewLine + "--importsecuritypatterns"
            + Environment.NewLine + "    imports security URL patterns from the Contensive5 GitHub repository"
            + Environment.NewLine + "    into the aoSecurityUrlPatterns table, skipping duplicates, link-alias"
            + Environment.NewLine + "    entries, and remote method addons. Use with -a for a single app."
            + "";
        //
        private const string MasterListUrl = "https://raw.githubusercontent.com/contensive/Contensive5/main/etc/securityUrlPatterns.txt";
        //
        // ====================================================================================================
        /// <summary>
        /// Fetch the master pattern list from GitHub and import into the site database.
        /// Skips patterns that already exist, match link-alias entries, or match remote method addons.
        /// </summary>
        public static void execute(CPClass cpServer, string appName) {
            try {
                //
                // -- fetch master list from GitHub
                Console.WriteLine($"Fetching master pattern list from {MasterListUrl}");
                string masterListContent;
                using (var httpClient = new HttpClient()) {
                    httpClient.Timeout = TimeSpan.FromSeconds(30);
                    var response = httpClient.GetAsync(MasterListUrl).Result;
                    if (!response.IsSuccessStatusCode) {
                        Console.WriteLine($"***** Error fetching master list: HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
                        return;
                    }
                    masterListContent = response.Content.ReadAsStringAsync().Result;
                }
                //
                // -- parse master list into pattern records
                var patternsToImport = new List<PatternRecord>();
                foreach (string rawLine in masterListContent.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
                    string line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#")) { continue; }
                    string[] parts = line.Split('\t');
                    if (parts.Length < 2) { continue; }
                    string matchTarget = parts[0].Trim().ToLowerInvariant();
                    string pattern = parts[1].Trim().ToLowerInvariant();
                    if (string.IsNullOrEmpty(matchTarget) || string.IsNullOrEmpty(pattern)) { continue; }
                    if (matchTarget != "allowpath" && matchTarget != "path" && matchTarget != "url" && matchTarget != "user-agent") { continue; }
                    patternsToImport.Add(new PatternRecord { matchTarget = matchTarget, pattern = pattern });
                }
                Console.WriteLine($"Parsed {patternsToImport.Count} patterns from master list");
                if (patternsToImport.Count == 0) {
                    Console.WriteLine("No patterns to import.");
                    return;
                }
                //
                // -- import into one or all apps
                if (!string.IsNullOrEmpty(appName)) {
                    importForApp(appName, patternsToImport);
                } else {
                    foreach (var kvp in cpServer.core.serverConfig.apps) {
                        importForApp(kvp.Key, patternsToImport);
                    }
                }
            } catch (Exception ex) {
                Console.WriteLine($"***** Error: {ex.Message}");
            }
        }
        //
        // ====================================================================================================
        private static void importForApp(string appName, List<PatternRecord> patternsToImport) {
            Console.WriteLine($"");
            Console.WriteLine($"Importing patterns for application [{appName}]");
            try {
                using (var cpApp = new CPClass(appName)) {
                    //
                    // -- load existing patterns for deduplication
                    var existingPatterns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try {
                        using (DataTable dt = cpApp.Db.ExecuteQuery("SELECT pattern, matchTarget FROM aoSecurityUrlPatterns WHERE active=1")) {
                            foreach (DataRow row in dt.Rows) {
                                string p = (row["pattern"]?.ToString() ?? "").ToLowerInvariant();
                                string mt = (row["matchTarget"]?.ToString() ?? "").ToLowerInvariant();
                                if (!string.IsNullOrEmpty(p) && !string.IsNullOrEmpty(mt)) {
                                    existingPatterns.Add($"{mt}\t{p}");
                                }
                            }
                        }
                    } catch (Exception) {
                        // table may not exist yet
                    }
                    //
                    // -- load link aliases for exclusion
                    var linkAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try {
                        using (DataTable dt = cpApp.Db.ExecuteQuery("SELECT name FROM cclinkaliases WHERE active=1")) {
                            foreach (DataRow row in dt.Rows) {
                                string alias = (row["name"]?.ToString() ?? "").ToLowerInvariant().Trim();
                                if (!string.IsNullOrEmpty(alias)) {
                                    linkAliases.Add(alias);
                                }
                            }
                        }
                    } catch (Exception) {
                        // table may not exist
                    }
                    //
                    // -- load remote method addons for exclusion
                    var remoteMethods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try {
                        using (DataTable dt = cpApp.Db.ExecuteQuery("SELECT remoteAssetLink FROM ccaggregatefunctions WHERE active=1 AND remoteMethod=1 AND remoteAssetLink IS NOT NULL AND remoteAssetLink <> ''")) {
                            foreach (DataRow row in dt.Rows) {
                                string link = (row["remoteAssetLink"]?.ToString() ?? "").ToLowerInvariant().Trim();
                                if (!string.IsNullOrEmpty(link)) {
                                    remoteMethods.Add(link);
                                }
                            }
                        }
                    } catch (Exception) {
                        // table may not exist
                    }
                    //
                    // -- import patterns
                    int imported = 0;
                    int skippedDuplicate = 0;
                    int skippedLinkAlias = 0;
                    int skippedRemoteMethod = 0;
                    int skippedTooLong = 0;
                    int errors = 0;
                    //
                    foreach (var record in patternsToImport) {
                        //
                        // -- skip patterns longer than 255 chars (nvarchar(255) column limit)
                        if (record.pattern.Length > 255) {
                            skippedTooLong++;
                            continue;
                        }
                        string key = $"{record.matchTarget}\t{record.pattern}";
                        //
                        // -- skip if already exists
                        if (existingPatterns.Contains(key)) {
                            skippedDuplicate++;
                            continue;
                        }
                        //
                        // -- skip path patterns that match link aliases
                        if (record.matchTarget == "path" && linkAliases.Contains(record.pattern)) {
                            skippedLinkAlias++;
                            continue;
                        }
                        //
                        // -- skip path patterns that match remote method addons
                        if (record.matchTarget == "path" && remoteMethods.Contains(record.pattern)) {
                            skippedRemoteMethod++;
                            continue;
                        }
                        //
                        // -- insert
                        try {
                            string sqlPattern = cpApp.Db.EncodeSQLText(record.pattern);
                            string sqlMatchTarget = cpApp.Db.EncodeSQLText(record.matchTarget);
                            string sqlCategory = cpApp.Db.EncodeSQLText(record.matchTarget == "user-agent" ? "scanner-user-agent" : "scanner-path");
                            string sqlNow = cpApp.Db.EncodeSQLDate(DateTime.Now);
                            string sqlGuid = cpApp.Db.EncodeSQLText(Guid.NewGuid().ToString());
                            cpApp.Db.ExecuteNonQuery(
                                $"INSERT INTO aoSecurityUrlPatterns (name, pattern, matchTarget, category, active, dateAdded, createdBy, modifiedBy, modifiedDate, ccGuid)"
                                + $" VALUES ({sqlPattern}, {sqlPattern}, {sqlMatchTarget}, {sqlCategory}, 1, {sqlNow}, 0, 0, {sqlNow}, {sqlGuid})"
                            );
                            imported++;
                        } catch (Exception ex) {
                            Console.WriteLine($"  Error inserting pattern [{record.pattern}]: {ex.Message}");
                            errors++;
                        }
                    }
                    //
                    // -- flush cache so preroute filter picks up new patterns
                    cpApp.Cache.InvalidateAll();
                    //
                    Console.WriteLine($"  Imported:              {imported}");
                    Console.WriteLine($"  Skipped (duplicate):   {skippedDuplicate}");
                    Console.WriteLine($"  Skipped (link-alias):  {skippedLinkAlias}");
                    Console.WriteLine($"  Skipped (remote-method): {skippedRemoteMethod}");
                    if (skippedTooLong > 0) {
                        Console.WriteLine($"  Skipped (too long):    {skippedTooLong}");
                    }
                    if (errors > 0) {
                        Console.WriteLine($"  Errors:                {errors}");
                    }
                }
            } catch (Exception ex) {
                Console.WriteLine($"  ***** Error processing app [{appName}]: {ex.Message}");
            }
        }
        //
        // ====================================================================================================
        private class PatternRecord {
            public string matchTarget { get; set; }
            public string pattern { get; set; }
        }
    }
}
