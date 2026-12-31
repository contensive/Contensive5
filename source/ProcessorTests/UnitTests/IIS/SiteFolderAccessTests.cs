using Contensive.CLI.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Contensive.Processor.Tests.UnitTests.IIS;

[TestClass]
//
// ------- uses a folder in the Windows temp folder, no iis and no server configuration needed
//
public class SiteFolderAccessTests {
    //
    private static readonly SecurityIdentifier siteSid = new("S-1-5-82-1-2-3-4-5");
    private static readonly SecurityIdentifier serviceSid = new("S-1-5-82-9-9-9-9-9");
    private static readonly SecurityIdentifier namedSid = new("S-1-5-21-1-2-3-1001");
    private static readonly SecurityIdentifier everyone = new(WellKnownSidType.WorldSid, null);
    private static readonly SecurityIdentifier iusr = new("S-1-5-17");
    private string root = "";
    //
    [TestInitialize]
    public void setup() {
        root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"contensive-acl-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "sub"));
        System.IO.File.WriteAllText(System.IO.Path.Combine(root, "sub", "a.txt"), "a");
        allow(root, everyone, FileSystemRights.FullControl);
    }
    //
    [TestCleanup]
    public void cleanup() => System.IO.Directory.Delete(root, true);
    //
    private static void allow(string path, SecurityIdentifier sid, FileSystemRights rights, bool protect = false) {
        var folder = new System.IO.DirectoryInfo(path);
        DirectorySecurity security = folder.GetAccessControl();
        if (protect) { security.SetAccessRuleProtection(true, true); }
        security.AddAccessRule(new FileSystemAccessRule(sid, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        folder.SetAccessControl(security);
    }
    //
    private static FileSystemRights rightsOf(FileSystemSecurity security, SecurityIdentifier sid) {
        FileSystemRights result = 0;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier))) {
            if (rule.IdentityReference.Equals(sid)) { result |= rule.FileSystemRights; }
        }
        return result;
    }
    //
    private DirectorySecurity folderSecurity(string name = "") => new System.IO.DirectoryInfo(System.IO.Path.Combine(root, name)).GetAccessControl();
    private FileSecurity fileSecurity() => new System.IO.FileInfo(System.IO.Path.Combine(root, "sub", "a.txt")).GetAccessControl();
    //
    [TestMethod]
    public void limit_givesAccessToTheSiteOnly() {
        Assert.AreNotEqual(0, SiteFolderAccess.getUnwantedAccounts(root, false).Count);
        //
        List<string> failures = SiteFolderAccess.limit(root, siteSid, serviceSid, false);
        //
        Assert.AreEqual(0, failures.Count, string.Join("; ", failures));
        Assert.AreEqual(0, SiteFolderAccess.getUnwantedAccounts(root, false).Count);
        Assert.IsTrue(folderSecurity().AreAccessRulesProtected);
        Assert.IsTrue(SiteFolderAccess.canModify(root, siteSid));
        Assert.IsFalse(SiteFolderAccess.canModify(root, namedSid));
        // -- existing files inherit it
        Assert.IsTrue(rightsOf(fileSecurity(), siteSid).HasFlag(FileSystemRights.Modify));
        Assert.IsTrue(rightsOf(fileSecurity(), serviceSid).HasFlag(FileSystemRights.FullControl));
        Assert.IsTrue(rightsOf(fileSecurity(), new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)).HasFlag(FileSystemRights.FullControl));
        Assert.IsTrue(rightsOf(fileSecurity(), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)).HasFlag(FileSystemRights.FullControl));
        Assert.AreEqual((FileSystemRights)0, rightsOf(fileSecurity(), everyone));
        Assert.AreEqual((FileSystemRights)0, rightsOf(fileSecurity(), iusr));
    }
    //
    [TestMethod]
    public void limit_publicFolder_visitorsCanReadOnly() {
        SiteFolderAccess.limit(root, siteSid, null!, true);
        FileSystemRights rights = rightsOf(fileSecurity(), iusr);
        Assert.IsTrue(rights.HasFlag(FileSystemRights.Read));
        Assert.IsFalse(rights.HasFlag(FileSystemRights.Write));
        Assert.AreEqual(0, SiteFolderAccess.getUnwantedAccounts(root, true).Count);
        // -- the same access is a problem on a private folder
        Assert.AreEqual(1, SiteFolderAccess.getUnwantedAccounts(root, false).Count);
    }
    //
    [TestMethod]
    public void limit_keepsAccountsGivenAccessByName() {
        allow(root, namedSid, FileSystemRights.ReadAndExecute);
        SiteFolderAccess.limit(root, siteSid, null!, false);
        Assert.IsTrue(rightsOf(fileSecurity(), namedSid).HasFlag(FileSystemRights.ReadAndExecute));
    }
    //
    [TestMethod]
    public void limit_cleansFoldersWithTheirOwnPermissions() {
        allow(System.IO.Path.Combine(root, "sub"), namedSid, FileSystemRights.Read);
        allow(System.IO.Path.Combine(root, "sub"), everyone, FileSystemRights.FullControl, protect: true);
        SiteFolderAccess.limit(root, siteSid, null!, false);
        Assert.AreEqual((FileSystemRights)0, rightsOf(folderSecurity("sub"), everyone));
        Assert.IsTrue(rightsOf(folderSecurity("sub"), siteSid).HasFlag(FileSystemRights.Modify));
        Assert.IsTrue(rightsOf(folderSecurity("sub"), namedSid).HasFlag(FileSystemRights.Read));
    }
    //
    [TestMethod]
    [DataRow("S-1-5-21-1-2-3-513")]
    [DataRow("S-1-5-21-1-2-3-514")]
    [DataRow("S-1-5-21-1-2-3-515")]
    public void limit_removesDomainGroups(string sid) {
        SiteFolderAccess.limit(root, siteSid, null!, false);
        allow(root, new SecurityIdentifier(sid), FileSystemRights.Modify);
        Assert.AreEqual(1, SiteFolderAccess.getUnwantedAccounts(root, false).Count);
        SiteFolderAccess.limit(root, siteSid, null!, false);
        Assert.AreEqual(0, SiteFolderAccess.getUnwantedAccounts(root, false).Count);
        // -- an app pool account is not in the domain group, but a domain account is
        allow(root, new SecurityIdentifier(sid), FileSystemRights.Modify);
        Assert.IsFalse(SiteFolderAccess.canModify(root, serviceSid));
        Assert.IsTrue(SiteFolderAccess.canModify(root, namedSid));
    }
    //
    [TestMethod]
    public void limit_publicFolder_removesVisitorWriteAccess() {
        SiteFolderAccess.limit(root, siteSid, null!, true);
        allow(root, iusr, FileSystemRights.Modify);
        Assert.AreEqual(1, SiteFolderAccess.getUnwantedAccounts(root, true).Count);
        SiteFolderAccess.limit(root, siteSid, null!, true);
        allow(System.IO.Path.Combine(root, "sub"), iusr, FileSystemRights.Modify, protect: true);
        Assert.AreEqual(0, SiteFolderAccess.getUnwantedAccounts(root, true).Count);
        Assert.AreEqual(2, SiteFolderAccess.getOpenChildren(root, true, true, new List<string>()).Count);
        //
        SiteFolderAccess.limit(root, siteSid, null!, true);
        Assert.AreEqual(0, SiteFolderAccess.getOpenChildren(root, true, true, new List<string>()).Count);
        Assert.IsTrue(rightsOf(fileSecurity(), iusr).HasFlag(FileSystemRights.Read));
        Assert.IsFalse(rightsOf(fileSecurity(), iusr).HasFlag(FileSystemRights.Write));
    }
    //
    [TestMethod]
    public void openChildren_areFound() {
        var failures = new List<string>();
        SiteFolderAccess.limit(root, siteSid, null!, false);
        Assert.AreEqual(0, SiteFolderAccess.getOpenChildren(root, false, true, failures).Count);
        // -- a file open on its own is found only when files are included
        var file = new System.IO.FileInfo(System.IO.Path.Combine(root, "sub", "a.txt"));
        FileSecurity security = file.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(everyone, FileSystemRights.Read, AccessControlType.Allow));
        file.SetAccessControl(security);
        Assert.AreEqual(0, SiteFolderAccess.getOpenChildren(root, false, false, failures).Count);
        CollectionAssert.AreEqual(new List<string> { file.FullName }, SiteFolderAccess.getOpenChildren(root, false, true, failures));
        // -- an open folder is always found
        allow(System.IO.Path.Combine(root, "sub"), everyone, FileSystemRights.Read);
        Assert.AreEqual(1, SiteFolderAccess.getOpenChildren(root, false, false, failures).Count);
        //
        SiteFolderAccess.limit(root, siteSid, null!, false);
        Assert.AreEqual(0, SiteFolderAccess.getOpenChildren(root, false, true, failures).Count);
        Assert.AreEqual(0, failures.Count, string.Join("; ", failures));
    }
    //
    [TestMethod]
    public void movedFile_keepsOldAccess_untilLimited() {
        string openFolder = $"{root}-open";
        System.IO.Directory.CreateDirectory(openFolder);
        try {
            allow(openFolder, everyone, FileSystemRights.FullControl);
            System.IO.File.WriteAllText(System.IO.Path.Combine(openFolder, "b.txt"), "b");
            SiteFolderAccess.limit(root, siteSid, null!, false);
            System.IO.File.Move(System.IO.Path.Combine(openFolder, "b.txt"), System.IO.Path.Combine(root, "b.txt"));
            Assert.AreEqual(1, SiteFolderAccess.getOpenChildren(root, false, true, new List<string>()).Count);
            SiteFolderAccess.limit(root, siteSid, null!, false);
            Assert.AreEqual(0, SiteFolderAccess.getOpenChildren(root, false, true, new List<string>()).Count);
        } finally {
            System.IO.Directory.Delete(openFolder, true);
        }
    }
    //
    [TestMethod]
    public void hasAccessByName_ignoresGroups() {
        Assert.IsFalse(SiteFolderAccess.hasAccessByName(root, namedSid));
        allow(root, namedSid, FileSystemRights.Read);
        Assert.IsTrue(SiteFolderAccess.hasAccessByName(root, namedSid));
    }
    //
    [TestMethod]
    public void limit_canBeRepeated() {
        SiteFolderAccess.limit(root, siteSid, null!, true);
        int count = folderSecurity().GetAccessRules(true, true, typeof(SecurityIdentifier)).Count;
        SiteFolderAccess.limit(root, siteSid, null!, true);
        Assert.AreEqual(count, folderSecurity().GetAccessRules(true, true, typeof(SecurityIdentifier)).Count);
    }
    //
    [TestMethod]
    public void open_undoesLimit() {
        SiteFolderAccess.limit(root, siteSid, null!, false);
        SiteFolderAccess.open(root);
        Assert.IsFalse(folderSecurity().AreAccessRulesProtected);
        Assert.IsTrue(rightsOf(fileSecurity(), everyone).HasFlag(FileSystemRights.FullControl));
    }
    //
    [TestMethod]
    [DataRow(@"D:\inetpub\site1\www\", true)]
    [DataRow(@"D:\", false)]
    [DataRow(@"D:\www\", false)]
    [DataRow(@"\\server\share\site1\www\", false)]
    [DataRow(@"C:\Windows\System32\site", false)]
    public void path_isSafe(string path, bool expected) {
        Assert.AreEqual(expected, SiteFolderPath.isSafe(path, out _));
    }
    //
    [TestMethod]
    [DataRow(@"D:\inetpub\site1\", @"D:\inetpub\site1\files\", true)]
    [DataRow(@"D:\inetpub\site1\files\", @"D:\inetpub\site1\files", true)]
    [DataRow(@"D:\inetpub\site1\files\", @"D:\inetpub\site1\", false)]
    public void path_contains(string outer, string inner, bool expected) {
        Assert.AreEqual(expected, SiteFolderPath.contains(outer, inner));
    }
    //
    [TestMethod]
    [DataRow(@"D:\inetpub\site1\www\", @"D:\inetpub\site1\www", true)]
    [DataRow(@"D:\inetpub\site1\", @"D:\inetpub\site1\files\", true)]
    [DataRow(@"D:\inetpub\site1\www\", @"D:\inetpub\site10\www\", false)]
    [DataRow(@"D:\inetpub\site1", @"D:\inetpub\site10", false)]
    [DataRow(@"D:\inetpub\site1\www\", "", false)]
    public void path_overlaps(string pathA, string pathB, bool expected) {
        Assert.AreEqual(expected, SiteFolderPath.overlaps(pathA, pathB));
    }
}
