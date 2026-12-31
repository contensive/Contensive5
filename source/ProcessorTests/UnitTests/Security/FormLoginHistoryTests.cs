using Contensive.Processor.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Contensive.Processor.Tests.UnitTests.Security;

[TestClass]
public class FormLoginHistoryTests {
    //
    private static FormLoginHistory historyWith(string username, string password, bool passwordRequired, int userId, string message) {
        var history = new FormLoginHistory();
        history.add(new FormLoginResult(username, password, passwordRequired, userId, message, ""));
        return history;
    }
    //
    [TestMethod]
    public void find_nothingProcessed_returnsNull() {
        Assert.IsNull(new FormLoginHistory().find("jay", "secret", true, 0));
    }
    //
    [TestMethod]
    public void find_wrongPasswordSubmittedAgain_returnsTheFirstFailure() {
        var history = historyWith("jay", "typo", true, 0, "Username or password are incorrect.");
        var result = history.find("jay", "typo", true, 0);
        Assert.IsNotNull(result);
        Assert.IsFalse(result.success);
        Assert.AreEqual("Username or password are incorrect.", result.getUserErrorMessage("typo", true));
    }
    //
    [TestMethod]
    public void find_otherCredential_returnsNull() {
        var history = historyWith("jay", "typo", true, 0, "no");
        Assert.IsNull(history.find("jay", "secret", true, 0));
        Assert.IsNull(history.find("Jay", "typo", true, 0));
        Assert.IsNull(history.find("jay ", "typo", true, 0));
    }
    //
    [TestMethod]
    public void find_successSubmittedAgain_isCoveredWhileStillLoggedIn() {
        var history = historyWith("jay@example.com", "secret", true, 7, "");
        Assert.IsTrue(history.find("jay@example.com", "secret", true, 7).success);
    }
    //
    [TestMethod]
    public void find_successAfterLogoutOrUserChange_isProcessedAgain() {
        var history = historyWith("jay", "secret", true, 7, "");
        Assert.IsNull(history.find("jay", "secret", true, 0));
        Assert.IsNull(history.find("jay", "secret", true, 8));
    }
    //
    [TestMethod]
    public void find_emptyPasswordFailedInNoPasswordMode_stricterFormReportsMissingPassword() {
        var history = historyWith("jay", "", false, 0, "Admin users require password login.");
        var result = history.find("jay", "", true, 0);
        Assert.AreEqual("Password is required.", result.getUserErrorMessage("", true));
        Assert.AreEqual("Admin users require password login.", result.getUserErrorMessage("", false));
    }
    //
    [TestMethod]
    public void find_strictFailure_doesNotCoverNoPasswordAttempt() {
        var history = historyWith("jay", "", true, 0, "Password is required.");
        Assert.IsNull(history.find("jay", "", false, 0));
    }
    //
    [TestMethod]
    public void find_severalCredentials_eachIsRemembered() {
        var history = historyWith("jay", "typo", true, 0, "first");
        history.add(new FormLoginResult("sam", "typo", true, 0, "second", ""));
        Assert.AreEqual("first", history.find("jay", "typo", true, 0).getUserErrorMessage("typo", true));
        Assert.AreEqual("second", history.find("sam", "typo", true, 0).getUserErrorMessage("typo", true));
    }
}
