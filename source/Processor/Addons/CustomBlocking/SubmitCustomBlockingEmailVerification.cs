using Contensive.BaseClasses;
using System;
using Contensive.Models.Db;

namespace Contensive.Processor.Addons.CustomBlocking {
    public class SubmitCustomBlockingEmailVerification : Contensive.BaseClasses.AddonBaseClass {
        public override object Execute(CPBaseClass cp) {
            try {
                var returnObj = new SubmitCustomBlockingEmailVerificationReturnObj();
                string emailInput = cp.Doc.GetText("email");
                if (string.IsNullOrEmpty(emailInput)) {
                    //
                    // -- blank email
                    returnObj.success = false;
                    returnObj.errorMessage = "Please enter an email address.";
                    return returnObj;
                }
                //
                // -- validate email format server-side
                try {
                    var addr = new System.Net.Mail.MailAddress(emailInput);
                    if (addr.Address != emailInput) {
                        return new SubmitCustomBlockingEmailVerificationReturnObj {
                            success = false,
                            errorMessage = "Please enter a valid email address."
                        };
                    }
                } catch {
                    return new SubmitCustomBlockingEmailVerificationReturnObj {
                        success = false,
                        errorMessage = "Please enter a valid email address."
                    };
                }
                //
                // -- rate limit: count verification records for this email in the last hour
                // -- dateadded is saved with this server's clock, so do not compare it to getdate(). Sql Server can be in another time zone
                int maxSendsPerHour = cp.Site.GetInteger("VerificationMaxSendsPerHour", 5);
                if (maxSendsPerHour > 0) {
                    string rateSql = $"select count(*) as cnt from ccCustomBlockingVerificationEmails where emailSentTo={cp.Db.EncodeSQLText(emailInput)} and dateadded>{cp.Db.EncodeSQLDate(DateTime.Now.AddHours(-1))}";
                    using (var cs = cp.CSNew()) {
                        if (cs.OpenSQL(rateSql)) {
                            int recentCount = cs.GetInteger("cnt");
                            if (recentCount >= maxSendsPerHour) {
                                return new SubmitCustomBlockingEmailVerificationReturnObj {
                                    success = false,
                                    errorMessage = "Too many verification requests. Please wait before requesting another email."
                                };
                            }
                        }
                    }
                }
                //
                // -- rate limit: count verification records for this IP in the last hour
                string requestIp = cp.Request.RemoteIP;
                if (!string.IsNullOrEmpty(requestIp)) {
                    int maxSendsPerIpPerHour = cp.Site.GetInteger("VerificationMaxSendsPerIpPerHour", 10);
                    if (maxSendsPerIpPerHour > 0) {
                        string ipRateSql = $"select count(*) as cnt from ccCustomBlockingVerificationEmails where requestIp={cp.Db.EncodeSQLText(requestIp)} and dateadded>{cp.Db.EncodeSQLDate(DateTime.Now.AddHours(-1))}";
                        using (var cs = cp.CSNew()) {
                            if (cs.OpenSQL(ipRateSql)) {
                                int recentIpCount = cs.GetInteger("cnt");
                                if (recentIpCount >= maxSendsPerIpPerHour) {
                                    return new SubmitCustomBlockingEmailVerificationReturnObj {
                                        success = false,
                                        errorMessage = "Too many verification requests. Please wait before requesting another email."
                                    };
                                }
                            }
                        }
                    }
                }
                //
                // -- invalidate any existing unused verification records for this email
                cp.Db.ExecuteNonQuery($"update ccCustomBlockingVerificationEmails set used=1 where emailSentTo={cp.Db.EncodeSQLText(emailInput)} and (used=0 or used is null)");
                //
                // -- create new email verification record with expiration and request IP
                var newVerificationEmailRecord = DbBaseModel.addDefault<DbCustomBlockingVerificationEmailsModel>(cp);
                newVerificationEmailRecord.emailSentTo = emailInput;
                newVerificationEmailRecord.name = $"Email Verification sent to {emailInput}";
                newVerificationEmailRecord.expires = DateTime.Now.AddHours(24);
                newVerificationEmailRecord.requestIp = requestIp;
                newVerificationEmailRecord.save(cp);
                //
                // -- generate the token link pointing back to the blocked page (not this remote method endpoint)
                // -- use the Referer header (reliable for same-origin AJAX POST) to get the blocked page URL
                // -- validate the Referer host matches the request host before using it
                string token = cp.Security.EncryptTwoWay(newVerificationEmailRecord.ccguid);
                var encodedLinkStringBytes = System.Text.Encoding.UTF8.GetBytes(token);
                string encodedLinkString = System.Convert.ToBase64String(encodedLinkStringBytes);
                string serverUrl = "";
                string referer = cp.Request.Referer;
                if (!string.IsNullOrEmpty(referer)) {
                    try {
                        var refererUri = new Uri(referer);
                        if (refererUri.Host.Equals(cp.Request.Host, StringComparison.OrdinalIgnoreCase)) {
                            serverUrl = $"{refererUri.Scheme}://{refererUri.Host}{refererUri.AbsolutePath}";
                        }
                    } catch {
                        // -- invalid referer, fall through to default
                    }
                }
                if (string.IsNullOrEmpty(serverUrl)) {
                    serverUrl = $"{cp.Request.Protocol}{cp.Request.Host}/";
                }
                string url = $"{serverUrl}?token={encodedLinkString}";
                //
                // -- send the email
                string emailBody = $@"
                    <p>You were sent this email because a request was made at {cp.Request.Host} to use this email address to login. If you did not make this request ignore this email.</p>
                    <p>To validate your email on this site <b><a href=""{url}"">click here</a></b>.";
                cp.Email.send(emailInput, cp.Email.fromAddressDefault, "Email verification", emailBody);
                //
                returnObj.success = true;
                returnObj.successMessage = "A verification email was sent to the email address you entered below. Click the link in the email to confirm your email and complete the process.";
                return returnObj;
            } catch (Exception ex) {
                cp.Site.ErrorReport(ex);
                return new SubmitCustomBlockingEmailVerificationReturnObj {
                    success = false,
                    errorMessage = "An error occured when submitting your email"
                };
            }
        }
        //
        public class SubmitCustomBlockingEmailVerificationReturnObj {
            public bool success { get; set; }
            public string successMessage { get; set; }
            public string errorMessage { get; set; }
        }
    }
}
