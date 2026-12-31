using Contensive.Processor.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Contensive.Processor.Tests.UnitTests.Security;

[TestClass]
public class LogRedactionPolicyTests {
    //
    [TestMethod]
    [DataRow("password")]
    [DataRow("authPassword")]
    [DataRow("Authorization")]
    [DataRow("HTTP_AUTHORIZATION")]
    [DataRow("Cookie")]
    [DataRow("ALL_RAW")]
    [DataRow("otp")]
    [DataRow("eid")]
    [DataRow("confirm")]
    [DataRow("passwordTokenKey")]
    [DataRow("X-Api-Key")]
    public void getLogValue_secretName_isNotLogged(string name) {
        Assert.AreEqual(LogRedactionPolicy.redacted, LogRedactionPolicy.getLogValue(name, "s3cret"));
    }
    //
    [TestMethod]
    public void getLogValue_queryStringWithToken_isNotLogged() {
        Assert.AreEqual(LogRedactionPolicy.redacted, LogRedactionPolicy.getLogValue("QUERY_STRING", "passwordTokenKey=abc123"));
    }
    //
    [TestMethod]
    [DataRow("eid=abc123")]
    [DataRow("a=1&eid=abc123")]
    [DataRow("https://site.com/page?EID=abc123")]
    public void getLogValue_queryStringWithEid_isNotLogged(string value) {
        Assert.AreEqual(LogRedactionPolicy.redacted, LogRedactionPolicy.getLogValue("QUERY_STRING", value));
    }
    //
    [TestMethod]
    [DataRow("username", "jay")]
    [DataRow("QUERY_STRING", "pageid=5&templateid=2")]
    [DataRow("HTTP_REFERER", "https://site.com/?siteid=1&instanceid=7")]
    [DataRow("type", "login")]
    [DataRow("email", "jay@test.com")]
    public void getLogValue_ordinaryName_isLogged(string name, string value) {
        Assert.AreEqual(value, LogRedactionPolicy.getLogValue(name, value));
    }
    //
    [TestMethod]
    public void getLogForm_loginPost_hidesOnlyTheSecrets() {
        var form = new Dictionary<string, string> { { "csrfToken", "abc" }, { "username", "jay" }, { "password", "s3cret" }, { "otp", "123456" }, { "Type", "login" } };
        Dictionary<string, string> result = LogRedactionPolicy.getLogForm(form);
        CollectionAssert.AreEqual(new[] { "csrfToken", "username", "password", "otp", "Type" }, result.Keys.ToArray());
        Assert.AreEqual(LogRedactionPolicy.redacted, result["csrfToken"]);
        Assert.AreEqual("jay", result["username"]);
        Assert.AreEqual(LogRedactionPolicy.redacted, result["password"]);
        Assert.AreEqual(LogRedactionPolicy.redacted, result["otp"]);
        Assert.AreEqual("login", result["Type"]);
        // -- the posted form is still needed to log in
        Assert.AreEqual("s3cret", form["password"]);
    }
    //
    [TestMethod]
    public void getLogForm_noForm_isEmpty() {
        Assert.AreEqual(0, LogRedactionPolicy.getLogForm(null).Count);
    }
}
