using Contensive.Models.Db;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;

namespace Contensive.Processor.Tests.UnitTests.Security {
    //
    // -- pure tests of the account lockout rules, no database
    //
    [TestClass]
    public class AuthenticationLockoutPolicyTests {
        //
        [TestMethod]
        public void getWindowStart_isFifteenMinutesInThePast() {
            var now = new DateTime(2026, 12, 30, 12, 0, 0);
            Assert.AreEqual(new DateTime(2026, 12, 30, 11, 45, 0), AuthenticationLockoutPolicy.getWindowStart(now));
        }
        //
        [TestMethod]
        public void isLoginAllowed_threeFailuresInARow_locks() {
            Assert.IsFalse(AuthenticationLockoutPolicy.isLoginAllowed(new[] { false, false, false }));
        }
        //
        [TestMethod]
        public void isLoginAllowed_fewerThanThreeFailures_allows() {
            Assert.IsTrue(AuthenticationLockoutPolicy.isLoginAllowed(Array.Empty<bool>()));
            Assert.IsTrue(AuthenticationLockoutPolicy.isLoginAllowed(new[] { false }));
            Assert.IsTrue(AuthenticationLockoutPolicy.isLoginAllowed(new[] { false, false }));
        }
        //
        [TestMethod]
        public void isLoginAllowed_successAmongTheNewestThree_allows() {
            Assert.IsTrue(AuthenticationLockoutPolicy.isLoginAllowed(new[] { true, false, false }));
            Assert.IsTrue(AuthenticationLockoutPolicy.isLoginAllowed(new[] { false, false, true }));
        }
        //
        [TestMethod]
        public void countedLoginMethods_includePasswordAndEmpty_notLockoutRefusals() {
            CollectionAssert.IsSubsetOf(new[] { "password", "" }, AuthenticationLockoutPolicy.countedLoginMethods);
            Assert.IsFalse(AuthenticationLockoutPolicy.countedLoginMethods.Contains(AuthenticationLockoutPolicy.loginMethodLockout));
        }
        //
        [TestMethod]
        public void countedLoginMethods_excludeOtp() {
            // -- a wrong emailed code. A login with a right one is read by recentAttemptsSql
            Assert.IsFalse(AuthenticationLockoutPolicy.countedLoginMethods.Contains("otp"));
            Assert.IsFalse(AuthenticationLockoutPolicy.countedLoginMethods.Contains(AuthenticationLockoutPolicy.loginMethodOtpNotCounted));
            Assert.IsFalse(AuthenticationLockoutPolicy.recentAttemptsSql.Contains(AuthenticationLockoutPolicy.loginMethodOtpNotCounted));
        }
        //
        [TestMethod]
        public void recentAttemptsSql_filtersByUserWindowAndCountedMethods() {
            Assert.AreEqual(
                "select top 3 success from ccAuthenticationLog where memberid=@userId and dateadded>@lockoutDate and (loginMethod in ('password','') or loginMethod is null or (loginMethod='otp' and success=1)) order by id desc",
                AuthenticationLockoutPolicy.recentAttemptsSql);
        }
    }
}
