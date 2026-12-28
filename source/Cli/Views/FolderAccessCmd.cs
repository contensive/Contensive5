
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
                    List<string> problems = audit(cp);
                    foreach (string problem in problems) { Console.WriteLine($"  {problem}"); }
                    if (problems.Count == 0) { Console.WriteLine("  Folder access is limited to this site."); }
                    return;
                case "limit":
                    limit(cp);
                    return;
                case "open":
                    foreach (SiteFolder folder in getFolders(cp)) {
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
            SecurityIdentifier siteAccount = getSiteAccount(cp);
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
        internal static List<string> audit(CPClass cp) {
            var result = new List<string>();
            var openFolders = new List<string>();
            var openAccounts = new List<string>();
            SecurityIdentifier siteAccount = getSiteAccount(cp);
            foreach (SiteFolder folder in getFolders(cp)) {
                List<string> accounts = SiteFolderAccess.getUnwantedAccounts(folder.path, folder.isPublic);
                if (accounts.Count > 0) {
                    openFolders.Add(folder.name);
                    openAccounts.AddRange(accounts);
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
