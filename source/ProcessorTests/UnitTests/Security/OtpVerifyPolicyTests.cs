using Contensive.Processor.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.Linq;

namespace Contensive.Processor.Tests.UnitTests.Security;
//
//====================================================================================================
/// <summary>
/// The guess limit for emailed one-time codes. The counting itself is one SQL statement in
/// LoginByEmailOtpController; here each guess is counted in memory and then judged.
/// </summary>
[TestClass()]
public class OtpVerifyPolicyTests {
    //
    private sealed class Code {
        public int id;
        public string otp;
        public int attempts;
    }
    //
    private static OtpGuessOutcome guess(List<Code> codes, string submitted, int max = 5) {
        foreach (var code in codes) { code.attempts++; }
        return OtpVerifyPolicy.evaluate(codes.Select(c => new OtpCandidate(c.id, c.otp, c.attempts)).ToList(), submitted, max, out _);
    }
    //
    private static List<Code> oneCode() => [new Code { id = 1, otp = "123456" }];
    //
    [TestMethod]
    public void RightCodeFirstTime_Accepted() {
        Assert.AreEqual(OtpGuessOutcome.accept, guess(oneCode(), "123456"));
    }
    //
    [TestMethod]
    public void FourWrongThenRight_Accepted() {
        var codes = oneCode();
        for (int i = 0; i < 4; i++) { Assert.AreEqual(OtpGuessOutcome.wrongCode, guess(codes, "000000")); }
        Assert.AreEqual(OtpGuessOutcome.accept, guess(codes, "123456"));
    }
    //
    [TestMethod]
    public void FiveWrongThenRight_Refused() {
        var codes = oneCode();
        for (int i = 0; i < 5; i++) { Assert.AreEqual(OtpGuessOutcome.wrongCode, guess(codes, "000000")); }
        Assert.AreEqual(OtpGuessOutcome.matchedCodeLimitReached, guess(codes, "123456"));
        Assert.AreEqual(OtpGuessOutcome.allCodesLimitReached, guess(codes, "000000"));
    }
    //
    [TestMethod]
    public void NewCodeAfterTheLimit_HasItsOwnAllowance() {
        var codes = oneCode();
        for (int i = 0; i < 6; i++) { guess(codes, "000000"); }
        codes.Add(new Code { id = 2, otp = "654321" });
        for (int i = 0; i < 4; i++) { Assert.AreEqual(OtpGuessOutcome.wrongCode, guess(codes, "000000")); }
        Assert.AreEqual(OtpGuessOutcome.accept, guess(codes, "654321"));
    }
    //
    [TestMethod]
    public void TwoActiveCodes_OneGuessCountsAgainstBoth() {
        var codes = oneCode();
        codes.Add(new Code { id = 2, otp = "654321" });
        for (int i = 0; i < 5; i++) { guess(codes, "000000"); }
        Assert.AreEqual(OtpGuessOutcome.matchedCodeLimitReached, guess(codes, "123456"));
        Assert.AreEqual(OtpGuessOutcome.matchedCodeLimitReached, guess(codes, "654321"));
    }
    //
    [TestMethod]
    public void ManyWrongGuesses_OnlyTheLimitIsComparedInAnyOrder() {
        // -- attempt numbers are unique per request, whatever order parallel requests are judged in
        var compared = Enumerable.Range(1, 100).Reverse().Count(attempt => OtpVerifyPolicy.isWithinLimit(attempt, 5));
        Assert.AreEqual(5, compared);
    }
    //
    [TestMethod]
    public void ZeroLimit_IsNoLimit() {
        var codes = oneCode();
        for (int i = 0; i < 50; i++) { Assert.AreEqual(OtpGuessOutcome.wrongCode, guess(codes, "000000", 0)); }
        Assert.AreEqual(OtpGuessOutcome.accept, guess(codes, "123456", 0));
    }
    //
    [TestMethod]
    [DataRow(0, 5, 5)]
    [DataRow(-1, 5, 5)]
    [DataRow(int.MinValue, 10, 10)]
    [DataRow(1, 5, 1)]
    [DataRow(25, 10, 25)]
    public void SavedLimit_BlankZeroOrNegativeIsTheDefault(int saved, int defaultLimit, int expected) {
        // -- a blank site property is read as 0
        Assert.AreEqual(expected, OtpVerifyPolicy.getLimit(saved, defaultLimit));
    }
    //
    [TestMethod]
    public void DefaultLimits() {
        Assert.AreEqual(5, OtpVerifyPolicy.defaultMaxVerifyAttempts);
        Assert.AreEqual(5, OtpVerifyPolicy.defaultMaxSendsPerHour);
        Assert.AreEqual(10, OtpVerifyPolicy.defaultMaxSendsPerIpPerHour);
    }
    //
    [TestMethod]
    [DataRow("request", false, "")]
    [DataRow("verify", false, "")]
    [DataRow("request", true, "request")]
    [DataRow("verify", true, "verify")]
    [DataRow("login", false, "login")]
    [DataRow("", false, "")]
    [DataRow(null, false, null)]
    public void EmailCodeForms_AreIgnoredWhenEmailCodeLoginIsOff(string posted, bool allowed, string expected) {
        Assert.AreEqual(expected, OtpVerifyPolicy.getAllowedFormType(posted, allowed, ["request", "verify"]));
    }
    //
    [TestMethod]
    public void NoActiveCodes_IsAWrongCode() {
        Assert.AreEqual(OtpGuessOutcome.wrongCode, guess([], "123456"));
    }
    //
    [TestMethod]
    public void History_SameSubmitReturnsTheFirstResult() {
        var history = new OtpVerifyHistory<string>();
        history.add("a@test.com", "123456", "first");
        Assert.IsTrue(history.tryGet("a@test.com", "123456", out string result));
        Assert.AreEqual("first", result);
        Assert.IsFalse(history.tryGet("a@test.com", "000000", out _));
        Assert.IsFalse(history.tryGet("b@test.com", "123456", out _));
    }
    //
    [TestMethod]
    public void SendHistory_TwoFormsSendOneCode() {
        var history = new OtpSendHistory<string>();
        int sent = 0;
        string send() => $"code {++sent}";
        Assert.AreEqual("code 1", history.once("a@test.com", send));
        Assert.AreEqual("code 1", history.once(" A@test.com", send));
        Assert.AreEqual(1, sent);
        Assert.AreEqual("code 2", history.once("b@test.com", send));
    }
    //
    [TestMethod]
    public void SendHistory_AFailedSendCanBeTriedAgain() {
        var history = new OtpSendHistory<string>();
        Assert.ThrowsExactly<InvalidOperationException>(() => history.once("a@test.com", () => throw new InvalidOperationException()));
        Assert.AreEqual("sent", history.once("a@test.com", () => "sent"));
    }
}
