using System;
using System.Collections.Generic;
using System.Linq;

namespace Contensive.Models.Db {
    /// <summary>
    /// Pure decision rules for account lockout: three failed password logins in a row within the last
    /// 15 minutes lock the account. A wrong emailed code (OTP) does not count, codes have their own limits.
    /// No database access here so it can be unit tested.
    /// This file is also compiled into ProcessorTests (linked source) because Models is strong-named.
    /// </summary>
    internal static class AuthenticationLockoutPolicy {
        /// <summary>failures older than this do not count</summary>
        internal const int windowMinutes = 15;
        /// <summary>failures in a row that lock the account</summary>
        internal const int failureLimit = 3;
        /// <summary>
        /// loginMethod logged for an attempt refused because the account is locked. It is not a counted method,
        /// so trying again does not extend the lock.
        /// </summary>
        internal const string loginMethodLockout = "lockout";
        /// <summary>
        /// loginMethod logged for a refused OTP event that is not a wrong code (rate limit, expired code, verify limit).
        /// Kept for audit. Like a wrong code, it does not count.
        /// </summary>
        internal const string loginMethodOtpNotCounted = "otp-notcounted";
        /// <summary>
        /// loginMethod values that count. Failures logged without a method are stored as null (an empty string is
        /// written as null), empty is included for rows written any other way.
        /// "otp" is not here: a wrong code says nothing about the password. A login with a right code is added in recentAttemptsSql.
        /// </summary>
        internal static readonly string[] countedLoginMethods = { "password", "" };
        //
        /// <summary>
        /// The oldest dateAdded that counts. now must come from the same clock that writes dateAdded (application server time).
        /// </summary>
        internal static DateTime getWindowStart(DateTime now) => now.AddMinutes(-windowMinutes);
        //
        /// <summary>
        /// The newest counted log rows for a user. A login with an emailed code counts as a success, so it ends a lock.
        /// Parameters @userId and @lockoutDate (see getWindowStart).
        /// </summary>
        internal static string recentAttemptsSql {
            get {
                string methodList = string.Join(",", countedLoginMethods.Select(method => $"'{method}'"));
                return $"select top {failureLimit} success from ccAuthenticationLog where memberid=@userId and dateadded>@lockoutDate and (loginMethod in ({methodList}) or loginMethod is null or (loginMethod='otp' and success=1)) order by id desc";
            }
        }
        //
        /// <summary>
        /// false if the newest attempts in the window are all failures and there are at least failureLimit of them
        /// </summary>
        /// <param name="successNewestFirst">success flag of the counted attempts inside the window, newest first</param>
        internal static bool isLoginAllowed(IEnumerable<bool> successNewestFirst) {
            int failCnt = 0;
            foreach (bool success in successNewestFirst.Take(failureLimit)) {
                if (success) { return true; }
                failCnt++;
            }
            return failCnt < failureLimit;
        }
    }
}
