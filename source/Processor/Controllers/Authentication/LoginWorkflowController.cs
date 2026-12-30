
using Contensive.BaseClasses;
using Contensive.Models.Db;
using Contensive.Processor.Models.Domain;
using NLog;
using System;
using System.Collections.Generic;
using System.Linq;
using static Contensive.Processor.Constants;
//
namespace Contensive.Processor.Controllers {
    //
    //========================================================================
    /// <summary>
    /// Create and process a login form.
    /// For admin access, the default login form is used.
    /// For public use, the getLoginPage returns a blank html page and runs either the default login addon, or a replacement that can be selected in site-settings
    /// </summary>
    public static class LoginWorkflowController {
        //
        //========================================================================
        /// <summary>
        /// Process the login form username and password.
        /// if successful, return true else false
        /// The same credential submitted again in this request is not verified, logged or counted again.
        /// </summary>
        /// <param name="core"></param>
        /// <param name="requestUsername">The username submitted from the request</param>
        /// <param name="requestPassword">The password submitted from the request</param>
        /// <param name="requestIncludesPassword">true if the request includes a password property. if true, the no-password mode is blocked and a password is required. Typically used to create an admin/developer login</param>
        /// <returns></returns>
        public static bool processLogin(CoreController core, string requestUsername, string requestPassword, bool requestIncludesPassword, ref string UserErrorMessage) {
            try {
                //
                logger.Trace($"{core.logCommonMessage},loginController.processLoginFormDefault, requestUsername [" + requestUsername + "], requestPassword [" + requestPassword + "], requestIncludesPassword [" + requestIncludesPassword + "]");
                //
                if ((!core.session.visit.cookieSupport) && (core.session.visit.pageVisits > 1)) {
                    //
                    // -- no cookies
                    ErrorController.addUserError(core, "The login failed because cookies are disabled.");
                    return false;
                }
                //
                // -- a cookie-less request identified by its Authorization header uses that user's reusable visit, which
                //    must not change to another user. Cookie-less username/password logins are refused. Not recorded as
                //    processed, so /authenticate can process the fields after it starts a client session
                if (core.session.isHeaderSession) {
                    UserErrorMessage = "The login failed because cookies are disabled.";
                    logger.Info($"{core.logCommonMessage},processLogin refused, the request is authenticated by its Authorization header and has no session cookies");
                    return false;
                }
                //
                // -- this submit may have been processed already (authentication event, another login form)
                bool passwordRequired = isPasswordRequired(core, requestIncludesPassword);
                FormLoginResult processed = core.session.formLogins.find(requestUsername, requestPassword, passwordRequired, core.session.isAuthenticated ? core.session.user.id : 0);
                if (processed != null) {
                    UserErrorMessage = processed.getUserErrorMessage(requestPassword, passwordRequired);
                    if (!string.IsNullOrEmpty(processed.docUserError)) { ErrorController.addUserError(core, processed.docUserError); }
                    return processed.success;
                }
                //
                // -- attempt authentication use-cases
                int userId = AuthController.preflightAuthentication_returnUserId(core, core.session, requestUsername, requestPassword, requestIncludesPassword, ref UserErrorMessage);
                if (userId == 0) {
                    //
                    // -- getUserId failed, userError already added
                    // -- if login fails, do not logout. Current issue where a second longin process is running, fails, 
                    // -- and logs out because there is a 'username' collision with another addon which overwrites the global-space username variable
                    // -- informal survey of trusted sites leave you logged in if sign-on fails. 
                    logger.Info($"{core.logCommonMessage},{UserErrorMessage}");
                    core.session.formLogins.add(new FormLoginResult(requestUsername, requestPassword, passwordRequired, 0, UserErrorMessage, ""));
                    return false;
                }
                if (!AuthController.authenticateById(core, core.session, userId, "password")) {
                    ErrorController.addUserError(core, loginFailedError);
                    core.session.formLogins.add(new FormLoginResult(requestUsername, requestPassword, passwordRequired, 0, UserErrorMessage, loginFailedError));
                    return false;
                }
                core.session.formLogins.add(new FormLoginResult(requestUsername, requestPassword, passwordRequired, userId, UserErrorMessage, ""));
                //
                // -- implement auto login - if login-success and siteproperty.allowAutoLogin and form.autologin and not person.login, then set person.autoLogin=true
                if (core.docProperties.getBoolean("autoLogin") && core.siteProperties.getBoolean(sitePropertyName_AllowAutoLogin)) {
                    PersonModel user = PersonModel.create<PersonModel>(core.cpParent, userId);
                    if ((user != null) && !user.autoLogin) {
                        user.autoLogin = true;
                        user.save(core.cpParent);
                    }
                }
                LogController.addActivityCompletedVisit(core, "Login", "successful username/password login", core.session.user.id);
                return true;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// false if a login may succeed without a password (no-password mode)
        /// </summary>
        internal static bool isPasswordRequired(CoreController core, bool requestIncludesPassword)
            => requestIncludesPassword || !core.siteProperties.getBoolean(sitePropertyName_AllowNoPasswordLogin);
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }
}
