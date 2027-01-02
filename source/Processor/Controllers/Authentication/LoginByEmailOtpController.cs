
using Contensive.BaseClasses;
using Contensive.Models.Db;
using System;
using System.Collections.Generic;
using System.Data;
using static Contensive.Processor.Constants;

namespace Contensive.Processor.Controllers {
    //
    //========================================================================
    /// <summary>
    /// Helper methods for Login-by-Email OTP functionality shared across
    /// page-blocking addons and the auth workflow controller.
    /// </summary>
    public static class LoginByEmailOtpController {
        //
        //====================================================================================================
        /// <summary>
        /// Generate a 6-digit OTP, persist it to the database, and send the email.
        /// Returns whether the email belongs to an existing user.
        /// A second call for the same email in this request (a second login form) sends nothing and returns the first result.
        /// </summary>
        public static CreateOtpResult createAndSendOtp(CPBaseClass cp, string email)
            => ((CPClass)cp).core.session.otpSends.once(email, () => createAndSendNewOtp(cp, email, false));
        //
        //====================================================================================================
        /// <summary>
        /// Cancel the email's unused codes and send a new one. If a send limit refuses it, the unused codes keep working.
        /// A second call for the same email in this request (a second login form) does nothing and returns the first
        /// result, so it does not cancel the code just sent.
        /// </summary>
        public static CreateOtpResult resendOtp(CPBaseClass cp, string email)
            => ((CPClass)cp).core.session.otpSends.once(email, () => createAndSendNewOtp(cp, email, true));
        //
        //====================================================================================================
        /// <summary>
        /// check the send limits, create the code and send it
        /// </summary>
        /// <param name="cp"></param>
        /// <param name="email"></param>
        /// <param name="cancelUnusedCodes">true to cancel the email's unused codes, after the send limits allow a new one</param>
        private static CreateOtpResult createAndSendNewOtp(CPBaseClass cp, string email, bool cancelUnusedCodes) {
            //
            // -- rate limit: count OTP records for this email in the last hour
            // -- dateadded is saved with this server's clock, so do not compare it to getdate(). Sql Server can be in another time zone
            int maxSendsPerHour = OtpVerifyPolicy.getLimit(cp.Site.GetInteger(sitePropertyName_OtpMaxSendsPerHour, OtpVerifyPolicy.defaultMaxSendsPerHour), OtpVerifyPolicy.defaultMaxSendsPerHour);
            string rateSql = $"select count(*) as cnt from ccLoginByEmailOtp where email={cp.Db.EncodeSQLText(email)} and dateadded>{cp.Db.EncodeSQLDate(DateTime.Now.AddHours(-1))}";
            using (var cs = cp.CSNew()) {
                if (cs.OpenSQL(rateSql)) {
                    int recentCount = cs.GetInteger("cnt");
                    if (recentCount >= maxSendsPerHour) {
                        int userIdForLog = findUserIdByEmail(cp, email);
                        if (userIdForLog > 0) {
                            AuthenticationLogModel.logOtpNotCounted(cp, userIdForLog, "otp send rate limited");
                        }
                        return new CreateOtpResult {
                            success = false,
                            isNewUser = false,
                            rateLimited = true
                        };
                    }
                }
            }
            //
            // -- rate limit: count OTP records for this IP in the last hour
            string requestIp = cp.Request.RemoteIP;
            if (isIpRateLimited(cp, requestIp)) {
                return new CreateOtpResult {
                    success = false,
                    isNewUser = false,
                    rateLimited = true
                };
            }
            //
            if (cancelUnusedCodes) { invalidateOtp(cp, email); }
            //
            // -- generate 6-digit OTP using cryptographic random
            string otpCode = (GenericController.getRandomInteger(900000) + 100000).ToString();
            //
            // -- create OTP record
            var otpRecord = DbBaseModel.addDefault<LoginByEmailOtpModel>(cp);
            otpRecord.name = $"OTP for {email}";
            otpRecord.email = email;
            otpRecord.otp = otpCode;
            otpRecord.expires = DateTime.Now.AddMinutes(10);
            otpRecord.used = false;
            otpRecord.requestIp = requestIp;
            otpRecord.save(cp);
            //
            // -- check if user exists
            bool isNewUser = (findUserIdByEmail(cp, email) == 0);
            //
            // -- send OTP email
            string emailSubject = "Your Access Code";
            string emailBody;
            if (!isNewUser) {
                emailBody = $"<p>You requested access to {cp.Request.Host}.</p>"
                    + $"<p>Your one-time access code is: <b>{otpCode}</b></p>"
                    + "<p>This code will expire in 10 minutes.</p>"
                    + "<p>If you did not request this code, please ignore this email.</p>";
            } else {
                emailBody = $"<p>You requested access to {cp.Request.Host}.</p>"
                    + $"<p>Your one-time access code is: <b>{otpCode}</b></p>"
                    + "<p>This code will expire in 10 minutes. When you enter this code you will be asked to provide your name to complete registration.</p>"
                    + "<p>If you did not request this code, please ignore this email.</p>";
            }
            cp.Email.send(email, cp.Email.fromAddressDefault, emailSubject, emailBody);
            //
            return new CreateOtpResult {
                success = true,
                isNewUser = isNewUser
            };
        }
        //
        //====================================================================================================
        /// <summary>
        /// Verify an OTP code for a given email. If valid, marks the OTP as used.
        /// Every submit is one guess against each of the email's active codes. A code accepts no guess after
        /// OtpMaxVerifyAttempts guesses (blank or 0 is the default, 5), and can be used successfully once.
        /// The same code submitted again in this request (a second login widget) gets the first result, and is
        /// not counted or logged again.
        /// Returns the verification result including whether the code was expired.
        /// </summary>
        public static VerifyOtpResult verifyOtp(CPBaseClass cp, string email, string otpCode) {
            string submittedCode = (otpCode ?? "").Trim();
            var processed = ((CPClass)cp).core.session.otpVerifications;
            if (processed.tryGet(email, submittedCode, out VerifyOtpResult earlier)) { return earlier.asRepeat(); }
            VerifyOtpResult result = verifyNewSubmit(cp, email, submittedCode);
            processed.add(email, submittedCode, result);
            return result;
        }
        //
        //====================================================================================================
        /// <summary>
        /// count, then compare one submitted code
        /// </summary>
        private static VerifyOtpResult verifyNewSubmit(CPBaseClass cp, string email, string submittedCode) {
            //
            // -- look up user id for logging (0 if no user exists for this email)
            int userIdForLog = findUserIdByEmail(cp, email);
            DateTime now = DateTime.Now;
            //
            // -- count this guess against every active code before comparing. One statement, so parallel requests
            //    each get their own attempt number and no more than the limit are ever compared
            var countedCodes = new List<OtpCandidate>();
            string countSql = "update ccLoginByEmailOtp set verifyAttempts=isnull(verifyAttempts,0)+1"
                + " output inserted.id, inserted.otp, inserted.verifyAttempts"
                + " where email=@email and (used=0 or used is null) and expires>@now";
            using (DataTable dt = cp.Db.ExecuteQuery(countSql, new Dictionary<string, object> { { "@email", email }, { "@now", now } })) {
                foreach (DataRow row in dt.Rows) {
                    countedCodes.Add(new OtpCandidate(cp.Utils.EncodeInteger(row["id"]), cp.Utils.EncodeText(row["otp"]), cp.Utils.EncodeInteger(row["verifyAttempts"])));
                }
            }
            int maxAttempts = OtpVerifyPolicy.getLimit(cp.Site.GetInteger(sitePropertyName_OtpMaxVerifyAttempts, OtpVerifyPolicy.defaultMaxVerifyAttempts), OtpVerifyPolicy.defaultMaxVerifyAttempts);
            OtpGuessOutcome outcome = OtpVerifyPolicy.evaluate(countedCodes, submittedCode, maxAttempts, out int matchedId);
            if (outcome == OtpGuessOutcome.accept) {
                //
                // -- mark the code used. Only one of several parallel requests gets the row back
                string claimSql = "update ccLoginByEmailOtp set used=1, modifiedDate=@now output inserted.id where id=@id and (used=0 or used is null)";
                using (DataTable dt = cp.Db.ExecuteQuery(claimSql, new Dictionary<string, object> { { "@id", matchedId }, { "@now", now } })) {
                    if (dt.Rows.Count > 0) {
                        return new VerifyOtpResult {
                            valid = true,
                            expired = false
                        };
                    }
                }
                return refuseNotCounted(cp, userIdForLog, "otp code already used", false);
            }
            if (outcome == OtpGuessOutcome.matchedCodeLimitReached) {
                return refuseNotCounted(cp, userIdForLog, "otp verify too many attempts", true);
            }
            //
            // -- an expired code was not counted above, test for it separately
            string expiredSql = "select top 1 id from ccLoginByEmailOtp where email=@email and otp=@otp and (used=0 or used is null) and expires<=@now";
            using (DataTable dt = cp.Db.ExecuteQuery(expiredSql, new Dictionary<string, object> { { "@email", email }, { "@otp", submittedCode }, { "@now", now } })) {
                if (dt.Rows.Count > 0) {
                    if (userIdForLog > 0) {
                        AuthenticationLogModel.logOtpNotCounted(cp, userIdForLog, "otp code expired");
                    }
                    return new VerifyOtpResult {
                        valid = false,
                        expired = true
                    };
                }
            }
            if (outcome == OtpGuessOutcome.allCodesLimitReached) {
                //
                // -- same response as a wrong code, so it does not tell that the email has a code
                return refuseNotCounted(cp, userIdForLog, "otp verify too many attempts", false);
            }
            //
            // -- wrong code, log failure and delay to slow brute-force
            if (userIdForLog > 0) {
                AuthenticationLogModel.log(cp, userIdForLog, false, "login fail", "otp", "invalid otp code");
            }
            System.Threading.Thread.Sleep(3000);
            return new VerifyOtpResult {
                valid = false,
                expired = false
            };
        }
        //
        //====================================================================================================
        /// <summary>
        /// a refusal that is not a wrong code: logged for audit, not counted by the lockout policy
        /// </summary>
        private static VerifyOtpResult refuseNotCounted(CPBaseClass cp, int userId, string detail, bool tooManyAttempts) {
            if (userId > 0) {
                AuthenticationLogModel.logOtpNotCounted(cp, userId, detail);
            }
            System.Threading.Thread.Sleep(3000);
            return new VerifyOtpResult {
                valid = false,
                expired = false,
                tooManyAttempts = tooManyAttempts
            };
        }
        //
        //
        //====================================================================================================
        /// <summary>
        /// Find the user ID for an email address. If multiple users share the same email,
        /// returns the user with the lowest ID. Returns 0 if no user is found.
        /// </summary>
        public static int findUserIdByEmail(CPBaseClass cp, string email) {
            string sql = $"select top 1 id from ccmembers where email={cp.Db.EncodeSQLText(email)} order by id";
            using (var cs = cp.CSNew()) {
                if (cs.OpenSQL(sql)) {
                    return cs.GetInteger("id");
                }
            }
            return 0;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Check if the requesting IP has exceeded the OTP send rate limit.
        /// </summary>
        public static bool isIpRateLimited(CPBaseClass cp, string requestIp) {
            if (string.IsNullOrEmpty(requestIp)) { return false; }
            int maxSendsPerIpPerHour = OtpVerifyPolicy.getLimit(cp.Site.GetInteger(sitePropertyName_OtpMaxSendsPerIpPerHour, OtpVerifyPolicy.defaultMaxSendsPerIpPerHour), OtpVerifyPolicy.defaultMaxSendsPerIpPerHour);
            string rateSql = $"select count(*) as cnt from ccLoginByEmailOtp where requestIp={cp.Db.EncodeSQLText(requestIp)} and dateadded>{cp.Db.EncodeSQLDate(DateTime.Now.AddHours(-1))}";
            using (var cs = cp.CSNew()) {
                if (cs.OpenSQL(rateSql)) {
                    return cs.GetInteger("cnt") >= maxSendsPerIpPerHour;
                }
            }
            return false;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Invalidate all unused OTP records for the given email by marking them as used.
        /// Called before resending a new code so the old code cannot be reused.
        /// </summary>
        public static void invalidateOtp(CPBaseClass cp, string email) {
            cp.Db.ExecuteNonQuery($"update ccLoginByEmailOtp set used=1 where email={cp.Db.EncodeSQLText(email)} and (used=0 or used is null)");
        }
        //
        //====================================================================================================
        /// <summary>
        /// Result from createAndSendOtp
        /// </summary>
        public class CreateOtpResult {
            public bool success { get; set; }
            public bool isNewUser { get; set; }
            public bool rateLimited { get; set; }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Result from verifyOtp
        /// </summary>
        public class VerifyOtpResult {
            public bool valid { get; set; }
            public bool expired { get; set; }
            public bool tooManyAttempts { get; set; }
            /// <summary>true if this request already verified this code, and it was not counted again</summary>
            internal bool isRepeat { get; private set; }
            internal VerifyOtpResult asRepeat() => new VerifyOtpResult { valid = valid, expired = expired, tooManyAttempts = tooManyAttempts, isRepeat = true };
        }
    }
}
