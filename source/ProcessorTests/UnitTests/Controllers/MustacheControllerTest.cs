using Contensive.Processor;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Contensive.Processor.Tests.TestConstants;

namespace Contensive.Processor.Tests.UnitTests.Controllers;

[TestClass()]
public class MustacheControllerTest {

    [TestMethod()]
    public void renderStringToString_Test() {
        string source = "{{Name}}-{{#Phones}}x{{.}}y{{/Phones}}";
        string expect = $"Krishna-x555-555-5555yx666-666-6666y";
        var testobj = new { Name = "Krishna", Phones = new[] { "555-555-5555", "666-666-6666" } };
        using (CPClass cp = new()) {
            string result = cp.Mustache.Render(source, testobj);
            Assert.AreEqual(expect, result);
        }
    }
    //
    /// <summary>
    /// Rendering in a task or cli (an app, no web request) must not create a guest user just to check the debug setting.
    /// </summary>
    [TestMethod()]
    public void render_withoutUser_createsNoGuest() {
        using (CPClass cp = new(testAppName)) {
            Assert.AreEqual(0, cp.core.session.user.id, "the test needs a session without a user");
            string result = cp.Mustache.Render("Hello, {{name}}!", new { name = "John" });
            Assert.AreEqual("Hello, John!", result);
            Assert.AreEqual(0, cp.core.session.user.id, "render created a guest user");
        }
    }
    //
    /// <summary>
    /// The debug popup is added only for an authenticated developer with debugging on.
    /// </summary>
    [TestMethod()]
    [DataRow(true, true, true)]
    [DataRow(true, false, false)]
    [DataRow(false, true, false)]
    public void render_debugPopup_onlyForDebuggingDeveloper(bool developer, bool allowDebugging, bool expectPopup) {
        using (CPClass cp = new(testAppName)) {
            // -- in memory only, the developer flag is not saved
            cp.core.session.verifyUser();
            cp.core.session.visit.visitAuthenticated = true;
            cp.core.session.user.developer = developer;
            cp.core.visitProperty.setProperty("AllowDebugging", allowDebugging);
            string result = cp.Mustache.Render("Hello, {{name}}!", new { name = "John" });
            StringAssert.StartsWith(result, "Hello, John!");
            Assert.AreEqual(expectPopup, result.Contains("afwMustacheDebug"));
        }
    }
}
