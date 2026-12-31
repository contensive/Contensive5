
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Contensive.CLI.Controllers {
    /// <summary>
    /// Read and set the Windows permissions of one site folder. See patterns/iis-configuration.md, Folder access.
    /// No Contensive dependencies, so the unit tests can compile this file in as linked source.
    /// </summary>
    internal static class SiteFolderAccess {
        //
        private static readonly SecurityIdentifier systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        private static readonly SecurityIdentifier administratorsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        private static readonly SecurityIdentifier everyoneSid = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        //
        /// <summary>IUSR, the account IIS uses to read static files for anonymous visitors</summary>
        private static readonly SecurityIdentifier anonymousVisitorSid = new SecurityIdentifier("S-1-5-17");
        //
        /// <summary>groups that include accounts with no reason to use the site's folders, like the app pools of other sites</summary>
        private static readonly SecurityIdentifier[] broadSids = {
            everyoneSid,
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinGuestsSid, null),
            new SecurityIdentifier(WellKnownSidType.AnonymousSid, null),
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            new SecurityIdentifier("S-1-5-32-568") // IIS_IUSRS, all app pools
        };
        //
        private const InheritanceFlags inheritToAll = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        private const int genericAll = 0x10000000;
        //
        /// <summary>all a visitor needs. The last two are generic read and generic execute</summary>
        private const int visitorRights = (int)(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize) | unchecked((int)0x80000000) | 0x20000000;
        //
        // ====================================================================================================
        /// <summary>
        /// Limit the folder to SYSTEM, Administrators, the site's own account, and any account given access by name.
        /// Stops the folder inheriting access from the drive.
        /// </summary>
        /// <param name="path"></param>
        /// <param name="siteAccount">the app pool account, gets modify</param>
        /// <param name="serviceAccount">the Task Service account if it is not SYSTEM, gets full. Null if not needed</param>
        /// <param name="isPublic">true if IIS serves files from this folder to visitors</param>
        /// <returns>files and folders inside this folder that could not be updated</returns>
        internal static List<string> limit(string path, SecurityIdentifier siteAccount, SecurityIdentifier serviceAccount, bool isPublic) {
            var folder = new DirectoryInfo(path);
            DirectorySecurity current = folder.GetAccessControl(AccessControlSections.Access);
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            //
            // -- keep accounts given access by name, like a backup or deployment account
            foreach (FileSystemAccessRule rule in current.GetAccessRules(true, true, typeof(SecurityIdentifier))) {
                var sid = (SecurityIdentifier)rule.IdentityReference;
                if (isUnwanted(rule, isPublic)) { continue; }
                // -- the factory accepts generic rights, the FileSystemAccessRule constructor does not
                security.AddAccessRule((FileSystemAccessRule)security.AccessRuleFactory(sid, getMask(rule), false, rule.InheritanceFlags, rule.PropagationFlags, rule.AccessControlType));
            }
            if (isPublic) { set(security, anonymousVisitorSid, FileSystemRights.Read); }
            set(security, siteAccount, FileSystemRights.Modify);
            if (serviceAccount != null) { set(security, serviceAccount, FileSystemRights.FullControl); }
            set(security, administratorsSid, FileSystemRights.FullControl);
            set(security, systemSid, FileSystemRights.FullControl);
            //
            // -- one call, so the site never loses access while it is running
            folder.SetAccessControl(security);
            //
            var failures = new List<string>();
            limitChildren(folder, isPublic, failures);
            return failures;
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Undo limit. Everyone has full control and the folder inherits access from the drive.
        /// </summary>
        internal static void open(string path) {
            var folder = new DirectoryInfo(path);
            DirectorySecurity security = folder.GetAccessControl(AccessControlSections.Access);
            security.SetAccessRuleProtection(false, false);
            security.AddAccessRule(new FileSystemAccessRule(everyoneSid, FileSystemRights.FullControl, inheritToAll, PropagationFlags.None, AccessControlType.Allow));
            folder.SetAccessControl(security);
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Return the names of accounts with more access to this folder than they should have. Empty if access is limited.
        /// Checks the folder itself, see getOpenChildren for the items inside.
        /// </summary>
        internal static List<string> getUnwantedAccounts(string path, bool isPublic) {
            return getAllowRules(path)
                .Where(rule => isUnwanted(rule, isPublic))
                .Select(rule => (SecurityIdentifier)rule.IdentityReference)
                .Distinct()
                .Select(getAccountName)
                .ToList();
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Return the items inside a limited folder that are still open, because they have their own permissions or were moved here.
        /// </summary>
        /// <param name="path"></param>
        /// <param name="isPublic"></param>
        /// <param name="includeFiles">false to check only the subfolders, which is much faster on a large site</param>
        /// <param name="failures">items that could not be read</param>
        internal static List<string> getOpenChildren(string path, bool isPublic, bool includeFiles, List<string> failures) {
            var result = new List<string>();
            var pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(path));
            while (pending.Count > 0) {
                DirectoryInfo folder = pending.Pop();
                FileSystemInfo[] children;
                try {
                    children = includeFiles ? folder.GetFileSystemInfos() : folder.GetDirectories();
                } catch (Exception ex) {
                    failures.Add($"{folder.FullName}: {ex.Message}");
                    continue;
                }
                foreach (FileSystemInfo child in children) {
                    // -- a link can point outside the site
                    if ((child.Attributes & FileAttributes.ReparsePoint) != 0) { continue; }
                    try {
                        FileSystemSecurity security = child is DirectoryInfo childFolder
                            ? childFolder.GetAccessControl(AccessControlSections.Access)
                            : (FileSystemSecurity)((FileInfo)child).GetAccessControl(AccessControlSections.Access);
                        // -- include inherited rules, a file moved here keeps the ones from its old folder
                        if (getAllowRules(security).Any(rule => isUnwanted(rule, isPublic))) { result.Add(child.FullName); }
                    } catch (FileNotFoundException) {
                        // -- deleted since the list was read, normal in temp
                        continue;
                    } catch (DirectoryNotFoundException) {
                        continue;
                    } catch (Exception ex) {
                        failures.Add($"{child.FullName}: {ex.Message}");
                    }
                    if (child is DirectoryInfo nextFolder) { pending.Push(nextFolder); }
                }
            }
            return result;
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Return true if limit would leave this account its access, because it was given by name
        /// </summary>
        internal static bool hasAccessByName(string path, SecurityIdentifier account) {
            return account.Equals(systemSid) || getAllowRules(path).Any(rule => rule.IdentityReference.Equals(account));
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Return true if the site's account can create, change and delete files here, directly or as a member of a broad group.
        /// </summary>
        internal static bool canModify(string path, SecurityIdentifier siteAccount) {
            int mask = 0;
            foreach (FileSystemAccessRule rule in getAllowRules(path)) {
                var sid = (SecurityIdentifier)rule.IdentityReference;
                // -- a domain group includes only the accounts of that domain, not an app pool account
                bool isMember = isBroad(sid) && (sid.AccountDomainSid == null || sid.AccountDomainSid.Equals(siteAccount.AccountDomainSid));
                if (sid.Equals(siteAccount) || isMember) { mask |= getMask(rule); }
            }
            return (mask & genericAll) != 0 || (mask & (int)FileSystemRights.Modify) == (int)FileSystemRights.Modify;
        }
        //
        // ====================================================================================================
        // helpers
        // ====================================================================================================
        //
        private static List<FileSystemAccessRule> getAllowRules(string path) {
            return getAllowRules(new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access));
        }
        //
        private static List<FileSystemAccessRule> getAllowRules(FileSystemSecurity security) {
            return security.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Where(rule => rule.AccessControlType == AccessControlType.Allow)
                .ToList();
        }
        //
        private static int getMask(FileSystemAccessRule rule) {
            return (int)rule.FileSystemRights;
        }
        //
        /// <summary>
        /// Return true for a group that includes accounts with no reason to use the site's folders
        /// </summary>
        private static bool isBroad(SecurityIdentifier sid) {
            if (broadSids.Contains(sid)) { return true; }
            // -- Domain Users, Domain Guests, Domain Computers of any domain
            return sid.IsAccountSid() && (sid.Value.EndsWith("-513", StringComparison.Ordinal) || sid.Value.EndsWith("-514", StringComparison.Ordinal) || sid.Value.EndsWith("-515", StringComparison.Ordinal));
        }
        //
        private static bool isUnwanted(FileSystemAccessRule rule, bool isPublic) {
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (isBroad(sid)) { return true; }
            if (!sid.Equals(anonymousVisitorSid)) { return false; }
            if (!isPublic) { return true; }
            // -- visitors can read a public folder but not change it. Keep a rule that blocks them
            return rule.AccessControlType == AccessControlType.Allow && (getMask(rule) | visitorRights) != visitorRights;
        }
        //
        private static void set(DirectorySecurity security, SecurityIdentifier sid, FileSystemRights rights) {
            security.PurgeAccessRules(sid);
            security.AddAccessRule(new FileSystemAccessRule(sid, rights, inheritToAll, PropagationFlags.None, AccessControlType.Allow));
        }
        //
        /// <summary>
        /// Files and folders inside can have their own permissions. Remove only the unwanted ones.
        /// </summary>
        private static void limitChildren(DirectoryInfo folder, bool isPublic, List<string> failures) {
            FileSystemInfo[] children;
            try {
                children = folder.GetFileSystemInfos();
            } catch (Exception ex) {
                failures.Add($"{folder.FullName}: {ex.Message}");
                return;
            }
            foreach (FileSystemInfo child in children) {
                // -- a link can point outside the site
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0) { continue; }
                try {
                    if (child is DirectoryInfo childFolder) {
                        DirectorySecurity security = childFolder.GetAccessControl(AccessControlSections.Access);
                        if (removeUnwanted(security, isPublic)) { childFolder.SetAccessControl(security); }
                    } else if (child is FileInfo childFile) {
                        FileSecurity security = childFile.GetAccessControl(AccessControlSections.Access);
                        if (removeUnwanted(security, isPublic)) { childFile.SetAccessControl(security); }
                    }
                } catch (Exception ex) {
                    failures.Add($"{child.FullName}: {ex.Message}");
                }
                if (child is DirectoryInfo nextFolder) { limitChildren(nextFolder, isPublic, failures); }
            }
        }
        //
        /// <summary>
        /// Return true if something was removed
        /// </summary>
        private static bool removeUnwanted(FileSystemSecurity security, bool isPublic) {
            List<FileSystemAccessRule> unwanted = security.GetAccessRules(true, false, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Where(rule => isUnwanted(rule, isPublic))
                .ToList();
            if (unwanted.Count == 0) { return false; }
            foreach (FileSystemAccessRule rule in unwanted) { security.RemoveAccessRuleSpecific(rule); }
            // -- the site may have used the access that was removed, so let it inherit access from the site folder
            security.SetAccessRuleProtection(false, false);
            return true;
        }
        //
        private static string getAccountName(SecurityIdentifier sid) {
            try {
                return sid.Translate(typeof(NTAccount)).Value;
            } catch (IdentityNotMappedException) {
                return sid.Value;
            }
        }
    }
}
