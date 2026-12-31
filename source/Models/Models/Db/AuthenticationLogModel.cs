
using Contensive.BaseClasses;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;

namespace Contensive.Models.Db {
    /// <summary>
    /// Logs events related to user actvity
    /// </summary>
    public class AuthenticationLogModel : DbBaseModel {
        //
        //====================================================================================================
        /// <summary>
        /// table definition
        /// </summary>
        public static DbBaseTableMetadataModel tableMetadata { get; } = new DbBaseTableMetadataModel("Authentication Log", "ccAuthenticationLog", "default", false);
        // 
        // ====================================================================================================
        // -- instance properties
        // 
        public bool success { get; set; }
        public int memberId { get; set; }
        public string detail { get; set; }
        public string loginMethod { get; set; }
        //
        public static void log(CPBaseClass cp, int userid, bool success, string logMessage, string loginMethod, string detail) {
            var logRecord = DbBaseModel.addDefault<AuthenticationLogModel>(cp);
            logRecord.name = logMessage;
            logRecord.memberId = userid;
            logRecord.success = success;
            logRecord.loginMethod = loginMethod;
            logRecord.detail = detail;
            logRecord.save(cp);
        }
        //
        public static void log(CPBaseClass cp, int userid, bool success, string logMessage) {
            log(cp, userid, success, logMessage, "", "");
        }
        //
        public static void log(CPBaseClass cp, int userid, bool success) {
            log(cp, userid, success, success ? "login success" : "login fail");
        }
        /// <summary>
        /// record an attempt refused because the account is locked. Kept for audit but not counted by the lockout
        /// policy, so it does not extend the lock.
        /// </summary>
        /// <param name="cp"></param>
        /// <param name="userid"></param>
        public static void logLockoutRefusal(CPBaseClass cp, int userid) {
            log(cp, userid, false, "login fail", AuthenticationLockoutPolicy.loginMethodLockout, "refused, account locked");
        }
        /// <summary>
        /// record a refused OTP event that is not a wrong code. Kept for audit, like a wrong code it is not counted by the lockout policy.
        /// </summary>
        /// <param name="cp"></param>
        /// <param name="userid"></param>
        /// <param name="detail"></param>
        public static void logOtpNotCounted(CPBaseClass cp, int userid, string detail) {
            log(cp, userid, false, "login fail", AuthenticationLockoutPolicy.loginMethodOtpNotCounted, detail);
        }
        /// <summary>
        /// return true if login allowed. return false if policy fails and block login
        /// </summary>
        /// <param name="cp"></param>
        /// <param name="userId"></param>
        /// <returns></returns>
        public static bool allowLoginForLockoutPolicy(CPBaseClass cp, int userId) {
            DateTime windowStart = AuthenticationLockoutPolicy.getWindowStart(DateTime.Now);
            DataTable dt = cp.Db.ExecuteQuery(AuthenticationLockoutPolicy.recentAttemptsSql, new Dictionary<string, object> { { "@userId", userId }, { "@lockoutDate", windowStart } });
            if (dt == null || dt.Rows.Count == 0) return true;
            return AuthenticationLockoutPolicy.isLoginAllowed(dt.Rows.Cast<DataRow>().Select(row => cp.Utils.EncodeBoolean(row[0])));
        }
    }
}
