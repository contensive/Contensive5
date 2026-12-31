
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using Contensive.CLI.Controllers;
using Contensive.Processor;
using Contensive.Processor.Models.Domain;
using Microsoft.Win32;

namespace Contensive.CLI {
    //
    static class FolderAccessCmd {
        //
        // ====================================================================================================
        /// <summary>
        /// help text for this command
        /// </summary>
        internal static readonly string helpText = ""
            + Environment.NewLine
            + Environment.NewLine + "--folderaccess [check|limit|open]"
            + Environment.NewLine + "    Windows permissions of the site's folders (www, files, private, temp, app). Requires you first set the application with '-a appname'. Requires elevated permissions."
            + Environment.NewLine + "    check: (default) report who can use the folders, change nothing"
            + Environment.NewLine + "    limit: only SYSTEM, Administrators, the site's own app pool, and accounts given access by name. Visitors can read www and files."
            + Environment.NewLine + "    open: undo limit, everyone has full control";
        //
        private class SiteFolder {
            public string name;
            public string path;
            /// <summary>true if IIS serves files from this folder to visitors</summary>
            public bool isPublic;
        }
        //
        // ====================================================================================================
        //
        public static void execute(CPClass cpServer, string appName, string option) {
            if (string.IsNullOrEmpty(appName)) {
                Console.WriteLine("The --folderaccess command requires an application. Set it first with -a appname.");
                return;
            }
            if (!cpServer.core.serverConfig.apps.ContainsKey(appName)) {
                Console.WriteLine($"Application [{appName}] not found.");
                return;
            }
            using var cp = new CPClass(appName);
            switch ((option ?? "").ToLowerInvariant()) {
                case "":
                case "check":
                    List<string> problems = audit(cp, true);
                    foreach (string problem in problems) { Console.WriteLine($"  {problem}"); }
                    if (problems.Count == 0) { Console.WriteLine("  Folder access is limited to this site."); }
                    return;
                case "limit":
                    limit(cp);
                    return;
                case "open":
                    List<SiteFolder> folders = getFolders(cp);
                    foreach (SiteFolder folder in folders) { verifySafe(cp, folder); }
                    foreach (SiteFolder folder in folders) {
                        SiteFolderAccess.open(folder.path);
                        Console.WriteLine($"  {folder.name} [{folder.path}] is open to everyone.");
                    }
                    return;
                default:
                    Console.WriteLine($"Unknown option [{option}].{helpText}");
                    return;
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Limit access to the folders of this application. Everything is verified before the first change.
        /// </summary>
        internal static void limit(CPClass cp) {
            List<SiteFolder> folders = getFolders(cp);
            foreach (SiteFolder folder in folders) { verifySafe(cp, folder); }
            verifyVisitorsKeepAccess(folders);
            SecurityIdentifier siteAccount = getSiteAccount(cp);
            verifyOtherSitesKeepAccess(cp, folders, siteAccount);
            SecurityIdentifier serviceAccount = getTaskServiceAccount();
            foreach (SiteFolder folder in folders) {
                List<string> failures = SiteFolderAccess.limit(folder.path, siteAccount, serviceAccount, folder.isPublic);
                Console.WriteLine($"  {folder.name} [{folder.path}] is limited to this site.");
                if (failures.Count > 0) {
                    Console.WriteLine($"  WARNING: {failures.Count} item(s) inside could not be updated. The first is {failures[0]}");
                }
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Limit access for a site that was just created. A failure leaves the folders open and does not stop the command.
        /// </summary>
        internal static void limitNewSite(CPClass cp) {
            try {
                limit(cp);
            } catch (Exception ex) {
                Console.WriteLine($"\nThe site was created, but access to its folders was not limited. {ex.Message}");
                Console.WriteLine($"To try again, run cc -a {cp.core.appConfig.name} --folderaccess limit");
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Limit access for a new site when the command stopped before the site was finished, so its folders are not left open without a message.
        /// </summary>
        internal static void limitUnfinishedSite(string appName) {
            try {
                using var cp = new CPClass(appName);
                limit(cp);
            } catch (Exception ex) {
                Console.WriteLine($"\nWARNING: the site was not finished, and its folders are open to everyone. {ex.Message}");
                Console.WriteLine($"When the site is finished, run cc -a {appName} --folderaccess limit. If you do not need the site, delete its folders.");
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Return true if the www folder is already limited
        /// </summary>
        internal static bool isLimited(CPClass cp) {
            return SiteFolderAccess.getUnwantedAccounts(cp.core.appConfig.localWwwPath, true).Count == 0;
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Return a message for each problem with the folders of this application. Changes nothing.
        /// </summary>
        /// <param name="cp"></param>
        /// <param name="includeFiles">true to check every file, false to check only folders because serverdiagnostic runs every 15 minutes</param>
        internal static List<string> audit(CPClass cp, bool includeFiles) {
            var result = new List<string>();
            var openFolders = new List<string>();
            var openAccounts = new List<string>();
            SecurityIdentifier siteAccount = getSiteAccount(cp);
            foreach (SiteFolder folder in getFolders(cp)) {
                List<string> accounts = SiteFolderAccess.getUnwantedAccounts(folder.path, folder.isPublic);
                if (accounts.Count > 0) {
                    openFolders.Add(folder.name);
                    openAccounts.AddRange(accounts);
                } else {
                    var failures = new List<string>();
                    List<string> openChildren = SiteFolderAccess.getOpenChildren(folder.path, folder.isPublic, includeFiles, failures);
                    if (openChildren.Count > 0) {
                        result.Add($"{openChildren.Count} item(s) inside the {folder.name} folder have more access than they should. The first is {openChildren[0]}. Run cc -a {cp.core.appConfig.name} --folderaccess limit");
                    }
                    if (failures.Count > 0) {
                        result.Add($"{failures.Count} item(s) inside the {folder.name} folder could not be checked. The first is {failures[0]}");
                    }
                }
                if (!SiteFolderAccess.canModify(folder.path, siteAccount)) {
                    result.Add($"the site's app pool account cannot change files in the {folder.name} folder. Run cc -a {cp.core.appConfig.name} --folderaccess limit");
                }
            }
            if (openFolders.Count > 0) {
                result.Add($"folder access is open to {string.Join(", ", openAccounts.Distinct())} in {string.Join(", ", openFolders)}. Run cc -a {cp.core.appConfig.name} --folderaccess limit");
            }
            return result;
        }
        //
        // ====================================================================================================
        //
        private static List<SiteFolder> getFolders(CPClass cp) {
            AppConfigModel app = cp.core.appConfig;
            var folders = new List<SiteFolder> {
                new SiteFolder { name = "www", path = app.localWwwPath, isPublic = true },
                new SiteFolder { name = "files", path = app.localFilesPath, isPublic = true },
                new SiteFolder { name = "private", path = app.localPrivatePath, isPublic = false },
                new SiteFolder { name = "temp", path = app.localTempPath, isPublic = false }
            };
            if (!string.IsNullOrEmpty(app.localAppPath)) {
                folders.Add(new SiteFolder { name = "app", path = app.localAppPath, isPublic = true });
            }
            return folders.Where(x => !string.IsNullOrEmpty(x.path) && Directory.Exists(x.path)).ToList();
        }
        //
        /// <summary>
        /// Throw if limiting this folder could lock out something other than this site
        /// </summary>
        private static void verifySafe(CPClass cp, SiteFolder folder) {
            if (!SiteFolderPath.isSafe(folder.path, out string reason)) {
                throw new InvalidOperationException($"The {folder.name} folder [{folder.path}] was not changed because {reason}.");
            }
            foreach (var kvp in cp.core.serverConfig.apps) {
                if (kvp.Key.Equals(cp.core.appConfig.name, StringComparison.OrdinalIgnoreCase)) { continue; }
                var other = (AppConfigModel)kvp.Value;
                foreach (string otherPath in new[] { other.localWwwPath, other.localFilesPath, other.localPrivatePath, other.localTempPath, other.localAppPath }) {
                    if (SiteFolderPath.overlaps(folder.path, otherPath)) {
                        throw new InvalidOperationException($"The {folder.name} folder [{folder.path}] was not changed because application [{kvp.Key}] also uses it.");
                    }
                }
            }
        }
        //
        /// <summary>
        /// Throw if a private folder contains a public one, because visitors would lose access to the public one
        /// </summary>
        private static void verifyVisitorsKeepAccess(List<SiteFolder> folders) {
            foreach (SiteFolder folder in folders.Where(x => !x.isPublic)) {
                SiteFolder inside = folders.FirstOrDefault(x => x.isPublic && SiteFolderPath.contains(folder.path, x.path));
                if (inside != null) {
                    throw new InvalidOperationException($"Nothing was changed because the {folder.name} folder [{folder.path}] contains the {inside.name} folder [{inside.path}], which visitors need.");
                }
            }
        }
        //
        /// <summary>
        /// Throw if an IIS site that runs as another account uses one of these folders, like a separate CDN site
        /// </summary>
        private static void verifyOtherSitesKeepAccess(CPClass cp, List<SiteFolder> folders, SecurityIdentifier siteAccount) {
            foreach (var (siteName, account, path) in cp.core.webServer.getIisFolders()) {
                SiteFolder folder = folders.FirstOrDefault(x => SiteFolderPath.overlaps(x.path, path));
                if (folder == null || !Directory.Exists(path)) { continue; }
                SecurityIdentifier otherAccount = getSid(account);
                if (otherAccount.Equals(siteAccount)) { continue; }
                // -- the inner folder has the rules of both
                string innerPath = SiteFolderPath.contains(folder.path, path) ? path : folder.path;
                if (SiteFolderAccess.hasAccessByName(innerPath, otherAccount)) { continue; }
                throw new InvalidOperationException($"Nothing was changed because IIS site [{siteName}] also uses the {folder.name} folder [{folder.path}] and runs as [{account}]. Give that account access to the folder by name, then try again.");
            }
        }
        //
        private static SecurityIdentifier getSiteAccount(CPClass cp) {
            return getSid(cp.core.webServer.getAppPoolAccount(cp.core.appConfig.name));
        }
        //
        /// <summary>
        /// Return the account of the Contensive Task Service, or null if it is SYSTEM or not installed
        /// </summary>
        private static SecurityIdentifier getTaskServiceAccount() {
            using RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Contensive Task Service");
            string account = key?.GetValue("ObjectName") as string;
            if (string.IsNullOrEmpty(account) || account.Equals("LocalSystem", StringComparison.OrdinalIgnoreCase)) { return null; }
            return getSid(account);
        }
        //
        private static SecurityIdentifier getSid(string account) {
            // -- a local account can be written as .\name
            if (account.StartsWith(@".\", StringComparison.Ordinal)) { account = $"{Environment.MachineName}{account.Substring(1)}"; }
            try {
                return (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
            } catch (IdentityNotMappedException) {
                throw new InvalidOperationException($"The Windows account [{account}] was not found.");
            }
        }
    }
}
