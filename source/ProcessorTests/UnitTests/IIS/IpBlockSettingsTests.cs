using Contensive.IisUtil;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Contensive.Processor.Tests.UnitTests.IIS;

[TestClass]
//
// ------- builds the commands only, no iis and no server configuration needed
//
public class IpBlockSettingsTests {
    //
    private const string start = "set config \"site1\" -section:system.webServer/security/ipSecurity";
    private static readonly string emptyServer = getXml("");
    //
    /// <summary>
    /// the output of appcmd list config /xml
    /// </summary>
    private static string getXml(string entries, string attributes = "allowUnlisted=\"true\"") {
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<appcmd>\r\n  <CONFIG CONFIG.SECTION=\"system.webServer/security/ipSecurity\" path=\"MACHINE/WEBROOT/APPHOST/site1\" overrideMode=\"Inherit\" locked=\"false\">"
            + $"<system.webServer-security-ipSecurity {attributes}>{entries}</system.webServer-security-ipSecurity></CONFIG>\r\n</appcmd>";
    }
    //
    private static string deny(string ip) => $"<add ipAddress=\"{ip}\" allowed=\"false\" />";
    //
    /// <summary>
    /// assert exactly one command, with these changes
    /// </summary>
    private static void assertOneSave(string expectedChanges, string siteXml, string serverXml, params string[] ipAddresses) {
        List<string> commands = IpBlockSettings.getSyncArguments("site1", siteXml, serverXml, ipAddresses);
        Assert.AreEqual(1, commands.Count);
        Assert.AreEqual($"{start} {expectedChanges} /commit:apphost", commands[0]);
    }
    //
    private static void assertNoSave(string siteXml, string serverXml, params string[] ipAddresses) {
        Assert.AreEqual(0, IpBlockSettings.getSyncArguments("site1", siteXml, serverXml, ipAddresses).Count);
    }
    //
    [TestMethod]
    public void list_readsXml() {
        Assert.AreEqual("list config \"site1\" -section:system.webServer/security/ipSecurity /xml", IpBlockSettings.getListSiteArguments("site1"));
        Assert.AreEqual("list config -section:system.webServer/security/ipSecurity /xml", IpBlockSettings.getListServerArguments());
    }
    //
    [TestMethod]
    public void unchanged_savesNothing() {
        assertNoSave(getXml(deny("1.1.1.1") + deny("2.2.2.2")), emptyServer, "2.2.2.2", "1.1.1.1", "1.1.1.1");
        // IIS does not return default values
        assertNoSave(getXml("<add ipAddress=\"1.1.1.1\" />", ""), emptyServer, "1.1.1.1");
        // the default subnet mask is a single address
        assertNoSave(getXml("<add ipAddress=\"1.1.1.1\" subnetMask=\"255.255.255.255\" />"), emptyServer, "1.1.1.1");
    }
    //
    [TestMethod]
    public void emptyList() {
        assertNoSave(getXml(""), emptyServer);
        assertOneSave("/-\"[ipAddress='1.1.1.1']\" /-\"[ipAddress='2.2.2.2']\"", getXml(deny("1.1.1.1") + deny("2.2.2.2")), emptyServer);
    }
    //
    [TestMethod]
    public void add_savesOnce() {
        assertOneSave("/+\"[ipAddress='2.2.2.2',allowed='false']\" /+\"[ipAddress='3.3.3.3',allowed='false']\"",
            getXml(deny("1.1.1.1")), emptyServer, "1.1.1.1", "2.2.2.2", "3.3.3.3");
    }
    //
    [TestMethod]
    public void remove_savesOnce() {
        assertOneSave("/-\"[ipAddress='2.2.2.2']\"", getXml(deny("1.1.1.1") + deny("2.2.2.2")), emptyServer, "1.1.1.1");
    }
    //
    [TestMethod]
    public void mixed_savesOnce() {
        assertOneSave("/allowUnlisted:true /-\"[ipAddress='2.2.2.2']\" /\"[ipAddress='1.1.1.1'].allowed:false\" /+\"[ipAddress='3.3.3.3',allowed='false']\"",
            getXml($"<add ipAddress=\"1.1.1.1\" allowed=\"true\" />{deny("2.2.2.2")}", "allowUnlisted=\"false\""), emptyServer, "1.1.1.1", "3.3.3.3");
    }
    //
    [TestMethod]
    public void allowUnlisted_isTurnedOn() {
        assertOneSave("/allowUnlisted:true", getXml(deny("1.1.1.1"), "allowUnlisted=\"false\""), emptyServer, "1.1.1.1");
        // off for the server, and the site has no value or its own
        string serverXml = getXml("", "allowUnlisted=\"false\"");
        assertOneSave("/allowUnlisted:true", getXml(deny("1.1.1.1"), ""), serverXml, "1.1.1.1");
        assertNoSave(getXml(deny("1.1.1.1")), serverXml, "1.1.1.1");
    }
    //
    [TestMethod]
    public void otherEntries_areRemovedAsTheyExist() {
        assertOneSave("/-\"[ipAddress='10.0.0.0',subnetMask='255.255.255.0']\" /-\"[domainName='bad.com']\" /-\"[ipAddress='4.4.4.4']\" /+\"[ipAddress='10.0.0.0',allowed='false']\"",
            getXml("<add ipAddress=\"10.0.0.0\" subnetMask=\"255.255.255.0\" allowed=\"false\" /><add domainName=\"bad.com\" /><add ipAddress=\"4.4.4.4\" allowed=\"true\" />"),
            emptyServer, "10.0.0.0");
    }
    //
    [TestMethod]
    public void sameAddress_withAndWithoutSubnetMask() {
        string siteXml = getXml($"{deny("10.0.0.0")}<add ipAddress=\"10.0.0.0\" subnetMask=\"255.255.255.0\" />");
        assertOneSave("/-\"[ipAddress='10.0.0.0',subnetMask='255.255.255.0']\"", siteXml, emptyServer, "10.0.0.0");
        assertOneSave("/-\"[ipAddress='10.0.0.0',subnetMask='255.255.255.255']\" /-\"[ipAddress='10.0.0.0',subnetMask='255.255.255.0']\"", siteXml, emptyServer);
    }
    //
    [TestMethod]
    public void ipv6_isComparedNormalized() {
        string siteXml = getXml(deny("2001:DB8:0:0::1"));
        assertNoSave(siteXml, emptyServer, "2001:db8::1");
        // removed as it exists, added normalized
        assertOneSave("/-\"[ipAddress='2001:DB8:0:0::1']\" /+\"[ipAddress='2001:db8::2',allowed='false']\"", siteXml, emptyServer, "2001:0DB8::0002", "2001:db8::2");
    }
    //
    [TestMethod]
    public void ipv6_zoneIsRemoved_andMappedIpv4IsIpv4() {
        assertOneSave("/+\"[ipAddress='fe80::1',allowed='false']\" /+\"[ipAddress='1.2.3.4',allowed='false']\"", emptyServer, emptyServer, "fe80::1%4", "::ffff:1.2.3.4", "1.2.3.4");
        assertNoSave(getXml(deny("fe80::1") + deny("1.2.3.4")), emptyServer, "fe80::1%4", "::ffff:1.2.3.4");
        // a mapped entry that is already in IIS is replaced
        assertOneSave("/-\"[ipAddress='::ffff:1.2.3.4']\" /+\"[ipAddress='1.2.3.4',allowed='false']\"", getXml(deny("::ffff:1.2.3.4")), emptyServer, "1.2.3.4");
        assertOneSave("/-\"[ipAddress='::ffff:1.2.3.4']\"", getXml(deny("::ffff:1.2.3.4") + deny("1.2.3.4")), emptyServer, "1.2.3.4");
    }
    //
    [TestMethod]
    public void inheritedEntries_areKept() {
        string serverXml = getXml(deny("9.9.9.9") + "<add ipAddress=\"8.8.8.8\" allowed=\"true\" />");
        string siteXml = getXml(deny("9.9.9.9") + "<add ipAddress=\"8.8.8.8\" allowed=\"true\" />" + deny("1.1.1.1"));
        assertNoSave(siteXml, serverXml, "1.1.1.1");
        assertNoSave(siteXml, serverXml, "1.1.1.1", "9.9.9.9");
        assertOneSave("/-\"[ipAddress='1.1.1.1']\"", siteXml, serverXml);
        // the request wins for an address that the server allows
        assertOneSave("/\"[ipAddress='8.8.8.8'].allowed:false\"", siteXml, serverXml, "1.1.1.1", "8.8.8.8");
    }
    //
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("ERROR ( message:Cannot find SITE object )")]
    [DataRow("<appcmd><CONFIG>")]
    [DataRow("<appcmd></appcmd>")]
    [DataRow("<appcmd><CONFIG><system.webServer-security-dynamicIpSecurity /></CONFIG></appcmd>")]
    public void unreadableXml_throws(string xml) {
        Assert.ThrowsException<InvalidOperationException>(() => IpBlockSettings.getSyncArguments("site1", xml, emptyServer, ["1.1.1.1"]));
        Assert.ThrowsException<InvalidOperationException>(() => IpBlockSettings.getSyncArguments("site1", emptyServer, xml, ["1.1.1.1"]));
    }
    //
    [TestMethod]
    public void longList_isSplit_onlyPastTheLimit() {
        List<string> ips = Enumerable.Range(0, 3000).Select(i => $"10.1.{i / 250}.{i % 250}").ToList();
        Assert.AreEqual(1, IpBlockSettings.getSyncArguments("site1", emptyServer, emptyServer, ips.Take(500)).Count);
        //
        List<string> commands = IpBlockSettings.getSyncArguments("site1", emptyServer, emptyServer, ips);
        int changesLength = ips.Sum(ip => $" /+\"[ipAddress='{ip}',allowed='false']\"".Length);
        int available = IpBlockSettings.maxArgumentsLength - $"{start} /commit:apphost".Length;
        Assert.AreEqual((int)Math.Ceiling(changesLength / (double)available), commands.Count);
        foreach (string command in commands) {
            Assert.IsTrue(command.Length <= IpBlockSettings.maxArgumentsLength);
            StringAssert.StartsWith(command, $"{start} /+");
            StringAssert.EndsWith(command, "]\" /commit:apphost");
        }
        // every address is added exactly once
        List<string> added = commands.SelectMany(x => x.Split('\'')).Where(x => x.StartsWith("10.1.")).ToList();
        CollectionAssert.AreEqual(ips, added);
    }
}
