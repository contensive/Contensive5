
using Contensive.BaseClasses;
using Contensive.Models.Db;
using Contensive.Processor.Controllers;
using System;

namespace Contensive.Processor.Addons.CustomBlocking {
    public class SubmitCustomBlockingRegistrationForm : Contensive.BaseClasses.AddonBaseClass {
        public override object Execute(CPBaseClass cp) {
            try {
                //
                // -- read inputs (token is the trust anchor, email from POST is ignored)
                string encryptedToken = cp.Doc.GetText("token");
                string firstName = HtmlController.sanitizeUserHtml(cp.Doc.GetText("firstname"));
                string lastName = HtmlController.sanitizeUserHtml(cp.Doc.GetText("lastname"));
                string password = cp.Doc.GetText("password");
                string userName = HtmlController.sanitizeUserHtml(cp.Doc.GetText("userName"));
                //
                // -- validate token is present
                if (string.IsNullOrEmpty(encryptedToken)) {
                    return new SubmitCustomBlockingRegistrationReturnObj {
                        success = false,
                        errorMessage = "Invalid or missing verification token. Please restart the verification process."
                    };
                }
                //
                // -- decode and decrypt token to get the verification record GUID
                string decryptedGuid;
                try {
                    var base64EncodedBytes = System.Convert.FromBase64String(encryptedToken);
                    string decodedToken = System.Text.Encoding.UTF8.GetString(base64EncodedBytes);
                    decryptedGuid = cp.Security.DecryptTwoWay(decodedToken);
                } catch {
                    return new SubmitCustomBlockingRegistrationReturnObj {
                        success = false,
                        errorMessage = "Invalid verification token. Please restart the verification process."
                    };
                }
                //
                // -- look up the verification record by GUID
                var verificationRecord = DbBaseModel.create<DbCustomBlockingVerificationEmailsModel>(cp, decryptedGuid);
                if (verificationRecord == null) {
                    return new SubmitCustomBlockingRegistrationReturnObj {
                        success = false,
                        errorMessage = "Verification record not found. Please restart the verification process."
                    };
                }
                //
                // -- check if the token has already been used (single-use enforcement)
                if (verificationRecord.used) {
                    return new SubmitCustomBlockingRegistrationReturnObj {
                        success = false,
                        errorMessage = "This verification link has already been used. Please request a new one."
                    };
                }
                //
                // -- check if the token has expired (24-hour TTL, backward-compatible with pre-existing records)
                if (verificationRecord.expires != DateTime.MinValue && verificationRecord.expires < DateTime.Now) {
                    return new SubmitCustomBlockingRegistrationReturnObj {
                        success = false,
                        errorMessage = "This verification link has expired. Please request a new one."
                    };
                }
                //
                // -- get the verified email from the server-side record (never trust POST data)
                string verifiedEmail = verificationRecord.emailSentTo;
                if (string.IsNullOrEmpty(verifiedEmail)) {
                    return new SubmitCustomBlockingRegistrationReturnObj {
                        success = false,
                        errorMessage = "Verification record is incomplete. Please restart the verification process."
                    };
                }
                //
                // -- mark the token as used before doing anything else (consume it)
                verificationRecord.used = true;
                verificationRecord.save(cp);
                //
                // -- check if the email already has an account
                int existingUserId = 0;
                using (var cs = cp.CSNew()) {
                    if (cs.OpenSQL($"select top 1 id from ccmembers where email = {cp.Db.EncodeSQLText(verifiedEmail)} order by id")) {
                        existingUserId = cs.GetInteger("id");
                    }
                }
                //
                int loginUserId;
                if (existingUserId > 0) {
                    //
                    // -- existing user: do NOT overwrite their account data
                    var existingUser = DbBaseModel.create<PersonModel>(cp, existingUserId);
                    if (existingUser == null) {
                        return new SubmitCustomBlockingRegistrationReturnObj {
                            success = false,
                            errorMessage = "An error occurred locating your account. Please try again."
                        };
                    }
                    //
                    // -- block admin/developer accounts from this passwordless flow
                    if (existingUser.admin || existingUser.developer) {
                        return new SubmitCustomBlockingRegistrationReturnObj {
                            success = false,
                            errorMessage = "Admin and developer accounts require password login."
                        };
                    }
                    //
                    // -- existing non-admin user: just log them in (do not touch password, name, etc.)
                    loginUserId = existingUser.id;
                } else {
                    //
                    // -- new user: validate required fields
                    if (string.IsNullOrWhiteSpace(firstName) || string.IsNullOrWhiteSpace(lastName)) {
                        return new SubmitCustomBlockingRegistrationReturnObj {
                            success = false,
                            errorMessage = "First name and last name are required."
                        };
                    }
                    //
                    // -- create a new user record
                    var newUser = DbBaseModel.addDefault<PersonModel>(cp);
                    newUser.email = verifiedEmail;
                    newUser.firstName = firstName;
                    newUser.lastName = lastName;
                    newUser.name = $"{firstName} {lastName}";
                    newUser.username = userName;
                    newUser.personTypeId = (int)PersonTypeEnum.Contact;
                    newUser.createdByVisit = false;
                    newUser.save(cp);
                    //
                    // -- set password via proper hashing
                    if (!string.IsNullOrEmpty(password)) {
                        AuthController.trySetPassword((CPClass)cp, password, newUser);
                    }
                    loginUserId = newUser.id;
                }
                //
                // -- defense-in-depth admin check (guard against TOCTOU race)
                var loginUser = DbBaseModel.create<PersonModel>(cp, loginUserId);
                if (loginUser != null && (loginUser.admin || loginUser.developer)) {
                    return new SubmitCustomBlockingRegistrationReturnObj {
                        success = false,
                        errorMessage = "Admin and developer accounts require password login."
                    };
                }
                //
                // -- add user to group
                cp.Group.AddUser("{208E01F2-F8F7-4DDE-B423-91EA6ACE0FCB}", loginUserId);
                //
                // -- log activity
                cp.Site.AddActivity(
                    "Registered via email verification",
                    $"{loginUser?.firstName} {loginUser?.lastName} ({verifiedEmail}) registered through custom blocking email verification.",
                    loginUserId,
                    ActivityLogModel.ActivityTypeNames.ContactUpdate
                );
                //
                // -- login using the secure method with login-method tag
                AuthController.loginByIdWithMethod(((CPClass)cp).core, ((CPClass)cp).core.session, loginUserId, false, "email-verification");
                //
                return new SubmitCustomBlockingRegistrationReturnObj {
                    success = true,
                    successMessage = "Registration submitted"
                };
            } catch (Exception ex) {
                cp.Site.ErrorReport(ex);
                return new SubmitCustomBlockingRegistrationReturnObj {
                    success = false,
                    errorMessage = "An error occurred while submitting your registration."
                };
            }
        }

        public class SubmitCustomBlockingRegistrationReturnObj {
            public bool success { get; set; }
            public string successMessage { get; set; }
            public string errorMessage { get; set; }
        }
    }
}
