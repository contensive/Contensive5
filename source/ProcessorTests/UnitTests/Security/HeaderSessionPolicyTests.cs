using Contensive.Processor.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Text;

namespace Contensive.Processor.Tests.UnitTests.Security;
//
//====================================================================================================
/// <summary>
/// Unit tests for header (Bearer/Basic) authenticated sessions (HeaderSessionPolicy).
/// SECURITY FIX: a header request reused the user's newest visit, which could be a browser's, and authenticated it.
/// </summary>
[TestClass]
public class HeaderSessionPolicyTests {
    //
    [TestMethod]
    public void getReusableVisitCriteria_onlyHeaderVisitsOfTheUser() {
        Assert.AreEqual(
            "(memberId=12)and(name='Header Authentication')and(lastVisitTime>'2026-12-30 11:00:00.000')",
            HeaderSessionPolicy.getReusableVisitCriteria(12, "'2026-12-30 11:00:00.000'"));
    }
    //
    [TestMethod]
    public void getNewVisitName_headerSession_isMarked() {
        Assert.AreEqual(HeaderSessionPolicy.headerVisitName, HeaderSessionPolicy.getNewVisitName(true, "user"));
        Assert.AreEqual(HeaderSessionPolicy.headerVisitName, HeaderSessionPolicy.getNewVisitName(true, "curl Bot"));
    }
    //
    [TestMethod]
    public void getNewVisitName_browserSession_keepsDetectedName() {
        Assert.AreEqual("user", HeaderSessionPolicy.getNewVisitName(false, "user"));
        Assert.AreEqual("Blank-Browser-Bot", HeaderSessionPolicy.getNewVisitName(false, "Blank-Browser-Bot"));
    }
    //
    [TestMethod]
    public void getNewVisitName_browserSession_cannotTakeTheMarker() {
        Assert.AreEqual("user", HeaderSessionPolicy.getNewVisitName(false, "Header Authentication"));
        Assert.AreEqual("user", HeaderSessionPolicy.getNewVisitName(false, "header authentication "));
    }
    //
    [TestMethod]
    public void shouldSendSessionCookies_headerSession_never() {
        Assert.IsFalse(HeaderSessionPolicy.shouldSendSessionCookies(fingerprintReused: false, isHeaderSession: true));
        Assert.IsFalse(HeaderSessionPolicy.shouldSendSessionCookies(fingerprintReused: true, isHeaderSession: true));
    }
    //
    [TestMethod]
    public void shouldSendSessionCookies_otherSessions_followFingerprintRule() {
        Assert.IsTrue(HeaderSessionPolicy.shouldSendSessionCookies(fingerprintReused: false, isHeaderSession: false));
        Assert.IsFalse(HeaderSessionPolicy.shouldSendSessionCookies(fingerprintReused: true, isHeaderSession: false));
    }
    //
    private static string basic(string usernamePassword) => $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes(usernamePassword))}";
    //
    [TestMethod]
    public void covers_sameCredential_isProcessedOnce() {
        var result = new HeaderLoginResult(basic("jay:secret"), 5, "");
        Assert.IsTrue(result.covers(basic("jay:secret")));
        Assert.IsTrue(result.covers(basic("jay:secret").Replace("Basic ", "basic ")));
        Assert.IsTrue(result.success);
    }
    //
    [TestMethod]
    public void covers_otherCredential_isNotCovered() {
        var result = new HeaderLoginResult(basic("jay:secret"), 0, "Username or password incorrect.");
        Assert.IsFalse(result.covers(basic("jay:Secret")));
        Assert.IsFalse(result.covers("Bearer abc"));
        Assert.IsFalse(result.covers(""));
        Assert.IsFalse(result.covers(null));
        Assert.IsFalse(result.success);
    }
    //
    [TestMethod]
    public void isHandledByDefaultAuthentication_onlyForSuccessfulBasic() {
        Assert.IsTrue(new HeaderLoginResult(basic("jay:secret"), 7, "").isHandledByDefaultAuthentication);
        Assert.IsFalse(new HeaderLoginResult(basic("jay:secret"), 0, "no").isHandledByDefaultAuthentication);
        Assert.IsFalse(new HeaderLoginResult("Bearer abc", 7, "").isHandledByDefaultAuthentication);
    }
    //
    [TestMethod]
    public void tryParseBasicCredential_splitsAtFirstColon() {
        Assert.IsTrue(HeaderSessionPolicy.tryParseBasicCredential(basic("jay:pa:ss\u00e9"), out string username, out string password));
        Assert.AreEqual("jay", username);
        Assert.AreEqual("pa:ss\u00e9", password);
    }
    //
    [TestMethod]
    public void tryParseBasicCredential_refusesMalformedValues() {
        Assert.IsFalse(HeaderSessionPolicy.tryParseBasicCredential("Basic !!!!!!!!", out _, out _));
        Assert.IsFalse(HeaderSessionPolicy.tryParseBasicCredential(basic("nocolon"), out _, out _));
        Assert.IsFalse(HeaderSessionPolicy.tryParseBasicCredential(basic(":password"), out _, out _));
        Assert.IsFalse(HeaderSessionPolicy.tryParseBasicCredential("Bearer abc", out _, out _));
    }
}
