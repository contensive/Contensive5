using Contensive.Addons.Status;
using Contensive.IisUtil;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Contensive.Processor.Tests.UnitTests.IIS;

[TestClass]
//
// ------- compares sample appcmd output, no iis and no server configuration needed
//
public class SiteAuditTests {
    //
    private static SiteAuditInput goodSite() => new() {
        siteName = "site1",
        isFramework = true,
        appPath = @"D:\inetpub\site1\www\",
        filesUrl = "/site1/files/",
        filesPath = @"D:\inetpub\site1\files\",
        appPoolXml = "<appcmd><APPPOOL APPPOOL.NAME=\"site1\" state=\"Started\"><add name=\"site1\" autoStart=\"true\" enable32BitAppOnWin64=\"true\" managedRuntimeVersion=\"v4.0\" managedPipelineMode=\"Integrated\" startMode=\"AlwaysRunning\"><processModel identityType=\"ApplicationPoolIdentity\" idleTimeout=\"00:00:00\" /></add></APPPOOL></appcmd>",
        siteXml = "<appcmd><SITE SITE.NAME=\"site1\" state=\"Started\"><site name=\"site1\"><bindings><binding protocol=\"http\" bindingInformation=\"*:80:www.site1.com\" /><binding protocol=\"https\" bindingInformation=\"*:443:www.site1.com\" /></bindings><application path=\"/\" applicationPool=\"site1\" preloadEnabled=\"true\"><virtualDirectory path=\"/\" physicalPath=\"D:\\inetpub\\site1\\www\" /><virtualDirectory path=\"/site1/files\" physicalPath=\"D:\\inetpub\\site1\\files\" /></application></site></SITE></appcmd>",
        preloadXml = "<system.webServer><applicationInitialization doAppInitAfterRestart=\"true\"><add initializationPage=\"/\" hostName=\"www.site1.com\" /></applicationInitialization></system.webServer>",
        dynamicIpXml = "<system.webServer><security><dynamicIpSecurity denyAction=\"AbortRequest\"><denyByConcurrentRequests enabled=\"true\" /><denyByRequestRate enabled=\"true\" /></dynamicIpSecurity></security></system.webServer>",
        directoryBrowseXml = "<system.webServer><directoryBrowse enabled=\"false\" /></system.webServer>",
        rewriteXml = "<system.webServer><rewrite><rules><rule name=\"BlockPathTraversal\" stopProcessing=\"true\" /><rule name=\"forward http to https\" enabled=\"true\"><conditions><add input=\"{HTTP_USER_AGENT}\" pattern=\"^IIS Application Initialization (Preload|Warmup)$\" negate=\"true\" /></conditions></rule></rules></rewrite></system.webServer>",
        compilationXml = "<system.web><compilation debug=\"false\" batch=\"false\" /></system.web>",
        customErrorsXml = "<system.web><customErrors mode=\"RemoteOnly\"></customErrors></system.web>",
        httpErrorsXml = "<system.webServer><httpErrors errorMode=\"DetailedLocalOnly\"><error statusCode=\"404\" path=\"404.htm\" /></httpErrors></system.webServer>"
    };
    //
    private static void assertOnly(SiteAuditInput input, string prefix, string text) {
        List<string> result = SiteAudit.audit(input);
        Assert.AreEqual(1, result.Count, string.Join("; ", result));
        StringAssert.StartsWith(result[0], prefix);
        StringAssert.Contains(result[0], text);
    }
    //
    [TestMethod]
    public void correctSite_hasNoFindings() {
        List<string> result = SiteAudit.audit(goodSite());
        Assert.AreEqual(0, result.Count, string.Join("; ", result));
    }
    //
    [TestMethod]
    [DataRow("state=\"Started\"", "state=\"Stopped\"", "error|", "app pool state")]
    [DataRow("v4.0", "", "error|", "CLR version")]
    [DataRow("enable32BitAppOnWin64=\"true\"", "enable32BitAppOnWin64=\"false\"", "error|", "32-Bit")]
    [DataRow("Integrated", "Classic", "error|", "pipeline")]
    [DataRow("AlwaysRunning", "OnDemand", "warning|", "start mode")]
    [DataRow("00:00:00", "00:20:00", "warning|", "idle time-out is [00:20:00], expected [00:00:00]")]
    [DataRow("ApplicationPoolIdentity", "LocalSystem", "warning|", "LocalSystem")]
    public void appPool_wrongSetting_isReported(string find, string replace, string prefix, string text) {
        SiteAuditInput input = goodSite();
        input.appPoolXml = input.appPoolXml.Replace(find, replace);
        assertOnly(input, prefix, text);
    }
    //
    [TestMethod]
    [DataRow("state=\"Started\"", "state=\"Stopped\"", "error|", "site state")]
    [DataRow("applicationPool=\"site1\"", "applicationPool=\"other\"", "warning|", "site app pool")]
    [DataRow("path=\"/site1/files\"", "path=\"/x\"", "error|", "[/site1/files] was not found")]
    [DataRow("site1\\www", "site1\\old", "warning|", "site folder")]
    [DataRow("protocol=\"https\"", "protocol=\"ftp\"", "warning|", "no https binding")]
    [DataRow("preloadEnabled=\"true\"", "preloadEnabled=\"false\"", "warning|", "Preload Enabled")]
    [DataRow("*:80:www.site1.com", "*:80:new.site1.com", "warning|", "has no http binding")]
    public void site_wrongSetting_isReported(string find, string replace, string prefix, string text) {
        SiteAuditInput input = goodSite();
        input.siteXml = input.siteXml.Replace(find, replace);
        assertOnly(input, prefix, text);
    }
    //
    [TestMethod]
    [DataRow("site1/files/")]
    [DataRow("site1/files")]
    [DataRow("//site1//files//")]
    public void filesUrl_typedDifferently_isFound(string filesUrl) {
        SiteAuditInput input = goodSite();
        input.filesUrl = filesUrl;
        List<string> result = SiteAudit.audit(input);
        Assert.AreEqual(0, result.Count, string.Join("; ", result));
    }
    //
    [TestMethod]
    public void rootAppPool_isTheOneTheSiteUses() {
        SiteAuditInput input = goodSite();
        Assert.AreEqual("site1", SiteAudit.getRootAppPool(input.siteXml, "x"));
        Assert.AreEqual("x", SiteAudit.getRootAppPool("", "x"));
        input.siteXml = input.siteXml.Replace("applicationPool=\"site1\"", "applicationPool=\"SharedPool\"");
        Assert.AreEqual("SharedPool", SiteAudit.getRootAppPool(input.siteXml, "x"));
        // -- the pool the site uses is missing
        input.appPoolXml = "";
        CollectionAssert.Contains(SiteAudit.audit(input), "error|IIS app pool [SharedPool] was not found");
    }
    //
    [TestMethod]
    public void iisFolders_listsSiteAccountAndPath() {
        List<string> result = IisFolders.list(
            "<appcmd><VDIR physicalPath=\"D:\\inetpub\\site1\\www\\\" path=\"/\" APP.NAME=\"site1/\" VDIR.NAME=\"site1/\" /><VDIR physicalPath=\"%SystemDrive%\\cdn\" path=\"/\" APP.NAME=\"cdn/\" VDIR.NAME=\"cdn/\" /><VDIR physicalPath=\"D:\\x\" path=\"/\" APP.NAME=\"broken/\" VDIR.NAME=\"broken/\" /></appcmd>",
            "<appcmd><APP path=\"/\" APP.NAME=\"site1/\" APPPOOL.NAME=\"site1\" SITE.NAME=\"site1\" /><APP path=\"/\" APP.NAME=\"cdn/\" APPPOOL.NAME=\"cdnPool\" SITE.NAME=\"cdn\" /><APP path=\"/\" APP.NAME=\"broken/\" APPPOOL.NAME=\"missing\" SITE.NAME=\"broken\" /></appcmd>",
            "<appcmd><APPPOOL APPPOOL.NAME=\"site1\"><add name=\"site1\"><processModel identityType=\"ApplicationPoolIdentity\" /></add></APPPOOL><APPPOOL APPPOOL.NAME=\"cdnPool\"><add name=\"cdnPool\"><processModel identityType=\"SpecificUser\" userName=\"server1\\cdn\" /></add></APPPOOL></appcmd>");
        CollectionAssert.AreEqual(new List<string> { @"site1|IIS AppPool\site1|D:\inetpub\site1\www\", $@"cdn|server1\cdn|{Environment.ExpandEnvironmentVariables("%SystemDrive%")}\cdn" }, result);
    }
    //
    [TestMethod]
    public void filesOnS3_needNoVirtualDirectory() {
        SiteAuditInput input = goodSite();
        input.filesUrl = "";
        input.siteXml = input.siteXml.Replace("path=\"/site1/files\"", "path=\"/x\"");
        Assert.AreEqual(0, SiteAudit.audit(input).Count);
    }
    //
    [TestMethod]
    public void missingPoolAndSite_areErrors() {
        List<string> result = SiteAudit.audit(new SiteAuditInput { siteName = "site1", isFramework = true, appPoolXml = "<appcmd></appcmd>", siteXml = "not xml" });
        CollectionAssert.Contains(result, "error|IIS app pool [site1] was not found");
        CollectionAssert.Contains(result, "error|IIS site [site1] was not found");
        Assert.AreEqual(2, result.Count, string.Join("; ", result));
    }
    //
    [TestMethod]
    public void preload_missingFeatureOrPage_isWarning() {
        SiteAuditInput input = goodSite();
        input.preloadXml = "";
        assertOnly(input, "warning|", "could not be read");
        input.preloadXml = "<system.webServer><applicationInitialization doAppInitAfterRestart=\"true\" /></system.webServer>";
        assertOnly(input, "warning|", "home page is not set");
    }
    //
    [TestMethod]
    public void security_offOrUnreadable_isWarning() {
        SiteAuditInput input = goodSite();
        input.dynamicIpXml = input.dynamicIpXml.Replace("denyByRequestRate enabled=\"true\"", "denyByRequestRate enabled=\"false\"");
        assertOnly(input, "warning|", "request rate");
        input = goodSite();
        input.dynamicIpXml = "";
        assertOnly(input, "warning|", "could not be read");
        input = goodSite();
        input.directoryBrowseXml = input.directoryBrowseXml.Replace("false", "true");
        assertOnly(input, "warning|", "directory browsing");
    }
    //
    [TestMethod]
    public void rewrite_problems_areWarnings() {
        SiteAuditInput input = goodSite();
        input.rewriteXml = input.rewriteXml.Replace("BlockPathTraversal", "other");
        assertOnly(input, "warning|", "BlockPathTraversal");
        input = goodSite();
        input.rewriteXml = input.rewriteXml.Replace("enabled=\"true\"", "enabled=\"false\"");
        assertOnly(input, "warning|", "[forward http to https] is missing or off");
        input = goodSite();
        input.rewriteXml = input.rewriteXml.Replace("IIS Application Initialization", "other");
        assertOnly(input, "warning|", "redirects the IIS preload request");
        input = goodSite();
        input.rewriteXml = "";
        assertOnly(input, "warning|", "rewrite rules could not be read");
    }
    //
    [TestMethod]
    public void webConfig_problems_areWarnings() {
        SiteAuditInput input = goodSite();
        input.compilationXml = input.compilationXml.Replace("debug=\"false\"", "debug=\"true\"");
        assertOnly(input, "warning|", "compilation debug is [true]");
        input = goodSite();
        input.customErrorsXml = input.customErrorsXml.Replace("RemoteOnly", "Off");
        assertOnly(input, "warning|", "customErrors mode is [Off]");
        input = goodSite();
        input.httpErrorsXml = input.httpErrorsXml.Replace("DetailedLocalOnly", "Detailed");
        assertOnly(input, "warning|", "errorMode is [Detailed]");
        input = goodSite();
        input.httpErrorsXml = "";
        assertOnly(input, "warning|", "could not be read");
    }
    //
    [TestMethod]
    public void webConfig_missingValues_areTheCorrectDefaults() {
        SiteAuditInput input = goodSite();
        input.compilationXml = "<system.web><compilation /></system.web>";
        input.customErrorsXml = "<system.web><customErrors /></system.web>";
        input.httpErrorsXml = "<system.webServer><httpErrors /></system.webServer>";
        Assert.AreEqual(0, SiteAudit.audit(input).Count);
    }
    //
    [TestMethod]
    public void coreSite_usesCoreSettings() {
        SiteAuditInput input = goodSite();
        input.isFramework = false;
        input.appPoolXml = input.appPoolXml.Replace("v4.0", "").Replace("enable32BitAppOnWin64=\"true\"", "enable32BitAppOnWin64=\"false\"").Replace("AlwaysRunning", "OnDemand");
        input.preloadXml = "";
        input.rewriteXml = "";
        List<string> result = SiteAudit.audit(input);
        Assert.AreEqual(0, result.Count, string.Join("; ", result));
        // -- left from before the site was converted to .NET Core, harmless
        input.appPoolXml = input.appPoolXml.Replace("managedRuntimeVersion=\"\"", "managedRuntimeVersion=\"v4.0\"");
        assertOnly(input, "warning|", "CLR version");
    }
    //
    [TestMethod]
    public void serverDiagnosticsAge_reportsOldResults() {
        var now = new DateTime(2026, 12, 28, 12, 0, 0);
        Assert.AreEqual("", ServerDiagnosticsAge.getError(now.AddMinutes(-15), now));
        Assert.AreEqual("", ServerDiagnosticsAge.getError(now.AddHours(-2), now));
        StringAssert.Contains(ServerDiagnosticsAge.getError(now.AddHours(-3), now), "2026-12-28 09:00");
        StringAssert.Contains(ServerDiagnosticsAge.getError(DateTime.MinValue, now), "never");
    }
}
