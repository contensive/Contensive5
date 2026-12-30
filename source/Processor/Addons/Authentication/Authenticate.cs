
using Contensive.Models.Db;
using Contensive.Processor.Controllers;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
//
namespace Contensive.Processor.Addons.Primitives {
    //
    //====================================================================================================
    /// <summary>
    /// Remote method to authenticate
    /// </summary>
    public class AuthenticateClass : Contensive.BaseClasses.AddonBaseClass {
        //
        //====================================================================================================
        /// <summary>
        /// process a username/password authentication with no success result.
        /// </summary>
        /// <param name="cp"></param>
        /// <returns></returns>
        public override object Execute(Contensive.BaseClasses.CPBaseClass cp) {
            string result = "";
            try {
                CoreController core = ((CPClass)cp).core;
                string username = core.docProperties.getText("username");
                string password = core.docProperties.getText("password");
                bool hasUsernamePassword = (!string.IsNullOrWhiteSpace(username)) && (!string.IsNullOrWhiteSpace(password));
                string basicAuthentication = core.docProperties.getText("authorization");
                //
                // -- session initialization may have processed this header already. It must not be verified, logged
                //    or counted a second time
                HeaderLoginResult headerLogin = core.session.headerLogin;
                bool headerProcessed = !hasUsernamePassword && headerLogin != null && headerLogin.covers(basicAuthentication);
                bool headerLoggedIn = headerProcessed && headerLogin.success && core.session.isAuthenticated && core.session.user.id == headerLogin.userId;
                //
                // -- a posted login form (type=login) with these fields was processed by the authentication event
                bool passwordRequired = LoginWorkflowController.isPasswordRequired(core, false);
                FormLoginResult formLogin = hasUsernamePassword ? core.session.formLogins.find(username, password, passwordRequired, core.session.isAuthenticated ? core.session.user.id : 0) : null;
                bool formLoggedIn = formLogin != null && formLogin.success;
                //
                // -- a login with posted fields belongs to the client's own visit. Move off the header user's reusable
                //    visit before logging out and in
                if (hasUsernamePassword) { core.session.startClientSession(); }
                //
                // -- start with a logout if logged in
                if (!headerLoggedIn && !formLoggedIn && (core.session.isAuthenticated || core.session.isRecognized())) { AuthController.logout(core, core.session); }
                //
                // -- test for username/password authentication
                if (hasUsernamePassword) {
                    if (formLoggedIn) {
                        turnOffAutoLogin(core);
                        return getSuccessResponse(core, "Username/Password Login");
                    }
                    if (formLogin != null) {
                        return getFailedResponse(core, "Username/Password Login", formLogin.getUserErrorMessage(password, passwordRequired));
                    }
                    //
                    // -- username and password provided, attempt username login
                    return authenticateUsernamePassword(core, username, password, "Username/Password Login");
                }
                //
                // -- test for header basic authentication
                if ((!string.IsNullOrWhiteSpace(basicAuthentication)) && (basicAuthentication.Length > 7) && (basicAuthentication.Substring(0, 6).ToLower(CultureInfo.InvariantCulture) == "basic ")) {
                    if (headerLoggedIn) {
                        turnOffAutoLogin(core);
                        return getSuccessResponse(core, "Basic Authentication");
                    }
                    string usernamePasswordEncoded = basicAuthentication.Substring(6);
                    byte[] usernamePasswordBytes = Convert.FromBase64String(usernamePasswordEncoded);
                    string[] usernamePassword = Encoding.ASCII.GetString(usernamePasswordBytes).Split(':');
                    if (usernamePassword.Length != 2) {
                        cp.Response.SetStatus(WebServerController.httpResponseStatus.Unauthorized);
                        return new AuthenticateResponse {
                            errors = ["Basic Authentication Failed."],
                            data = new AuthenticateResponseData()
                        };
                    }
                    if (headerProcessed && !headerLogin.success) {
                        return getFailedResponse(core, "Basic Authentication", headerLogin.userErrorMessage);
                    }
                    return authenticateUsernamePassword(core, usernamePassword[0], usernamePassword[1], "Basic Authentication");
                }
            } catch (Exception ex) {
                cp.Site.ErrorReport(ex);
            }
            return result;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Authenticate with username and password
        /// </summary>
        /// <param name="core"></param>
        /// <param name="username"></param>
        /// <param name="password"></param>
        /// <param name="errorPrefix"></param>
        /// <returns></returns>
        public static AuthenticateResponse authenticateUsernamePassword(CoreController core, string username, string password, string errorPrefix) {
            string userErrorMessage = "";
            int userId = AuthController.preflightAuthentication_returnUserId(core, core.session, username, password, false, ref userErrorMessage);
            if (userId == 0 || !AuthController.authenticateById(core, core.session, userId, "password")) {
                //
                // -- user was not found, or login failed
                return getFailedResponse(core, errorPrefix, userErrorMessage);
            }
            return getSuccessResponse(core, errorPrefix);
        }
        //
        //====================================================================================================
        /// <summary>
        /// as logout does, for a user this request already logged in
        /// </summary>
        private static void turnOffAutoLogin(CoreController core) {
            if (!core.session.user.autoLogin) { return; }
            core.session.user.autoLogin = false;
            core.session.user.save(core.cpParent);
        }
        //
        //====================================================================================================
        //
        private static AuthenticateResponse getFailedResponse(CoreController core, string errorPrefix, string userErrorMessage) {
            core.webServer.setResponseStatus(WebServerController.httpResponseStatus.Unauthorized);
            return new AuthenticateResponse {
                errors = [$"{errorPrefix} failed. {userErrorMessage}"],
                data = new AuthenticateResponseData()
            };
        }
        //
        //====================================================================================================
        /// <summary>
        /// response for the user now authenticated in this session
        /// </summary>
        private static AuthenticateResponse getSuccessResponse(CoreController core, string errorPrefix) {
            //
            // -- a header identified request has no cookies yet, the caller of authenticate expects them
            core.session.startClientSession();
            core.session.sendClientSessionCookies();
            var user = DbBaseModel.create<PersonModel>(core.cpParent, core.session.user.id);
            if (user == null) {
                core.webServer.setResponseStatus(WebServerController.httpResponseStatus.Unauthorized);
                return new AuthenticateResponse {
                    errors = new List<string> { $"{errorPrefix} user is not valid." },
                    data = new AuthenticateResponseData()
                };
            }
            LogController.addActivityCompletedVisit(core, "Login", $"{errorPrefix} successful", core.session.user.id);
            return new AuthenticateResponse {
                errors = new List<string>(),
                data = new AuthenticateResponseData {
                    firstName = user.firstName,
                    lastName = user.lastName,
                    email = user.email,
                    avatar = (!string.IsNullOrWhiteSpace(user.thumbnailFilename)) ? $"{core.appConfig.cdnFileUrl}{user.thumbnailFilename}" : (!string.IsNullOrWhiteSpace(user.imageFilename)) ? $"{core.appConfig.cdnFileUrl}{user.imageFilename}" : ""
                }
            };
        }
        /// <summary>
        /// Authenticate remote method reponse
        /// </summary>
        public class AuthenticateResponse {
            /// <summary>
            /// if no errors, this is basic user data
            /// </summary>
            public AuthenticateResponseData data = new();
            /// <summary>
            /// non-zero length list indicates an error
            /// </summary>
            public List<string> errors = new();

        }
        /// <summary>
        /// user data returned by authenticate remote method
        /// </summary>
        public class AuthenticateResponseData {
            /// <summary>
            /// user data on success
            /// </summary>
            public string firstName { get; set; }
            /// <summary>
            /// user data on success
            /// </summary>
            public string lastName { get; set; }
            /// <summary>
            /// user data on success
            /// </summary>
            public string email { get; set; }
            /// <summary>
            /// user data on success
            /// </summary>
            public string avatar { get; set; }
        }
    }
}
