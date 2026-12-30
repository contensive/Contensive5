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
    [DataRow("username", "jay")]
    [DataRow("type", "login")]
    [DataRow("email", "jay@test.com")]
    public void getLogValue_ordinaryName_isLogged(string name, string value) {
        Assert.AreEqual(value, LogRedactionPolicy.getLogValue(name, value));
    }
}
