using Contensive.Processor.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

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
}
