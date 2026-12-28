using Contensive.IisUtil;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Contensive.Processor.Tests.UnitTests.IIS;

[TestClass]
//
// ------- builds the commands only, no iis and no server configuration needed
//
public class PreloadSettingsTests {
    //
    private const string emptySection = "<system.webServer>\r\n  <applicationInitialization />\r\n</system.webServer>";
    //
    [TestMethod]
    public void appPool_alwaysRuns_withNoIdleTimeout() {
        Assert.AreEqual(
            "set apppool /apppool.name:\"site1\" /startMode:AlwaysRunning /processModel.idleTimeout:00:00:00",
            PreloadSettings.getAppPoolArguments("site1"));
    }
    //
    [TestMethod]
    public void app_preloadsRootApplication() {
        Assert.AreEqual("set app /app.name:\"site1/\" /preloadEnabled:true", PreloadSettings.getAppArguments("site1"));
    }
    //
    [TestMethod]
    public void section_addsHomePage_whenMissing() {
        string expected = "set config \"site1\" -section:system.webServer/applicationInitialization /doAppInitAfterRestart:true"
            + " /+\"[initializationPage='/',hostName='www.site1.com']\" /commit:apphost";
        Assert.AreEqual(expected, PreloadSettings.getSectionArguments("site1", "www.site1.com", emptySection));
        Assert.AreEqual(expected, PreloadSettings.getSectionArguments("site1", "www.site1.com", null));
    }
    //
    [TestMethod]
    public void section_updatesHomePage_whenItExists() {
        string current = "<applicationInitialization><add initializationPage=\"/\" hostName=\"old.site1.com\" /></applicationInitialization>";
        Assert.AreEqual(
            "set config \"site1\" -section:system.webServer/applicationInitialization /doAppInitAfterRestart:true"
            + " /[initializationPage='/'].hostName:\"www.site1.com\" /commit:apphost",
            PreloadSettings.getSectionArguments("site1", "www.site1.com", current));
    }
    //
    [TestMethod]
    public void section_addsHomePage_whenOnlyAnotherPageExists() {
        string current = "<applicationInitialization><add initializationPage=\"/other\" hostName=\"\" /></applicationInitialization>";
        StringAssert.Contains(PreloadSettings.getSectionArguments("site1", "www.site1.com", current), "/+\"[initializationPage='/'");
    }
}
