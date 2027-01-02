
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
    public static class AuthWorkflowController {
        //
        //=============================================================================
        /// <summary>
        /// Create and process the login page.
        /// On successful login, the user is authenticated and an empty string is returned.
        /// If the login was not successful, the login form is returned
        /// </summary>
        /// <returns></returns>
        public static string processGetAuthWorkflow(CoreController core, bool forceDefaultLoginForm, bool blockNoPasswordMode) {
            try {
                //
                logger.Trace($"{core.logCommonMessage},loginController.getLoginForm, forceDefaultLoginForm [" + forceDefaultLoginForm + "], requirePassword [" + blockNoPasswordMode + "]");
                //
                if (forceDefaultLoginForm || core.siteProperties.loginPageAddonId == 0) {
                    //
                    // -- use default login
                    return processGetAuthWorkflow_default(core, blockNoPasswordMode);
                }
                //
                // -- Custom Login
                AddonModel addon = core.cacheRuntime.addonCache.create(core.siteProperties.loginPageAddonId);
                if (addon == null) {
                    //
                    // -- custom login not valid, use default login
                    return processGetAuthWorkflow_default(core, blockNoPasswordMode);
                }
                string result = core.addon.execute(addon, new() {
                    addonType = CPUtilsBaseClass.addonContext.ContextPage,
                    errorContextMessage = "calling login form addon [" + core.siteProperties.loginPageAddonId + "] from internal method"
                });
                if (!string.IsNullOrEmpty(result)) {
                    //
                    // -- non-empty result, display the login html
                    return result;
                }
                //
                // -- login addon return empty (successful), redirect back to this page (without a method)
                string qs = core.doc.refreshQueryString;
                qs = GenericController.modifyQueryString(qs, "method", "");
                qs = GenericController.modifyQueryString(qs, "RequestBinary", "");
                return core.webServer.redirect("?" + qs, $"Custom login addon [{core.siteProperties.loginPageAddonId}] returned empty (success), redirect to refresh page");
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// process and return the default login form. If processing is successful, a blank response is returned
        /// </summary>
        /// <param name="core"></param>
        /// <param name="blockNoPasswordMode">If true, the no-password mode is blocked and a password is required.</param>
        /// <returns></returns>
        private static string processGetAuthWorkflow_default(CoreController core, bool blockNoPasswordMode) {
            try {
                //
                logger.Trace($"{core.logCommonMessage},loginController.getLoginForm_Default, requirePassword [" + blockNoPasswordMode + "]");
                //
                // -- process auth workflow forms
                //
                string userErrorMessage = "";
                string processFormType = core.docProperties.getText("type");
                if (!string.IsNullOrEmpty(processFormType) && !HtmlController.verifyCsrfToken(core)) {
                    userErrorMessage = "Invalid form submission.";
                    processFormType = "";
                }
                //
                // -- if email code login is off, ignore a posted email code form and show the normal login form
                bool allowLoginByEmailOtp = core.siteProperties.getBoolean(sitePropertyName_AllowLoginByEmailOtp, true);
                processFormType = OtpVerifyPolicy.getAllowedFormType(processFormType, allowLoginByEmailOtp, [FormTypeLoginByEmailOtpRequest, FormTypeLoginByEmailOtpVerify, FormTypeLoginByEmailOtpResend, FormTypeLoginByEmailOtpCancel]);
                if (processFormType == FormTypeLogin) {
                    //
                    // -- process a previous login for instance, and return blank if it is successful (legacy workflow)
                    string requestUsername = HtmlController.sanitizeUserHtml(core.cpParent.Doc.GetText("username"));
                    //
                    if (core.session.user.username == requestUsername && core.session.isAuthenticated) {
                        //
                        // -- default login is intercepted during default-auth-event, during core-constructor. If this user is authenticagted, skip process
                        return "";
                    }
                    // -- process the values the default-auth-event processed (unsanitized username), so a submit it already
                    //    verified is recognized and not verified, logged and counted again
                    string requestPassword = core.docProperties.getText("password");
                    bool passwordRequestValid = core.cpParent.Doc.IsProperty("password");
                    if (LoginWorkflowController.processLogin(core, core.docProperties.getText("username"), requestPassword, passwordRequestValid, ref userErrorMessage)) {
                        return "";
                    }
                }
                if (processFormType == FormTypePasswordRecovery) {
                    //
                    // -- process send password
                    string requestEmail = core.cpParent.Doc.GetText("email").Trim();
                    if (string.IsNullOrWhiteSpace(requestEmail)) {
                        userErrorMessage = "Email is required.";
                    } else if (!EmailController.verifyEmailAddress(core, requestEmail)) {
                        userErrorMessage = "Email is not valid.";
                    } else {
                        PasswordRecoveryWorkflowController.processPasswordRecoveryForm(core, requestEmail, ref userErrorMessage);
                        //
                        // -- always show confirmation page to prevent user enumeration
                        string loginLogoSrc_resetSent = getLoginLogoUrl(core);
                        string resetSentHtml = core.cpParent.Mustache.Render(Properties.Resources.Layout_PasswordResetSent, new { email = requestEmail, action = core.cpParent.Request.QueryString, loginLogoSrc = loginLogoSrc_resetSent });
                        return wrapInSystemTemplate(core, resetSentHtml);
                    }
                }
                if (processFormType == FormTypeLoginByEmailOtpRequest) {
                    //
                    // -- honeypot: if the hidden "website" field has a value, silently discard (bot submission)
                    if (!string.IsNullOrEmpty(core.cpParent.Doc.GetText("website"))) {
                        return getLoginOtpEmailForm(core, "");
                    }
                    //
                    // -- process OTP email request: generate OTP, send email, show code form
                    string otpEmail = core.cpParent.Doc.GetText("email").Trim();
                    if (string.IsNullOrWhiteSpace(otpEmail)) {
                        userErrorMessage = "Email is required.";
                    } else if (!EmailController.verifyEmailAddress(core, otpEmail)) {
                        userErrorMessage = "Email is not valid.";
                    } else {
                        //
                        // -- generate OTP, save record, send email
                        var otpResult = LoginByEmailOtpController.createAndSendOtp(core.cpParent, otpEmail);
                        if (otpResult.rateLimited) {
                            return getLoginOtpEmailForm(core, "Too many code requests. Please wait before requesting another code.");
                        }
                        //
                        // -- show OTP code entry form
                        return getLoginOtpCodeForm(core, otpEmail, "");
                    }
                    //
                    // -- email validation failed, show OTP email form with error
                    return getLoginOtpEmailForm(core, userErrorMessage);
                }
                if (processFormType == FormTypeLoginByEmailOtpVerify) {
                    //
                    // -- process OTP code verification
                    string otpEmail = core.cpParent.Doc.GetText("email").Trim();
                    string otpCode = core.cpParent.Doc.GetText("otp").Trim();
                    if (string.IsNullOrWhiteSpace(otpEmail) || string.IsNullOrWhiteSpace(otpCode)) {
                        return getLoginOtpCodeForm(core, otpEmail, "Please enter your access code.");
                    }
                    //
                    // -- verify OTP code
                    var verifyResult = LoginByEmailOtpController.verifyOtp(core.cpParent, otpEmail, otpCode);
                    if (!verifyResult.valid) {
                        if (verifyResult.tooManyAttempts) {
                            return getLoginOtpEmailForm(core, "Too many incorrect attempts. Please request a new code.");
                        }
                        if (verifyResult.expired) {
                            return getLoginOtpEmailForm(core, "Your access code has expired. Please request a new code.");
                        }
                        return getLoginOtpCodeForm(core, otpEmail, "Invalid access code. Please check your code and try again.");
                    }
                    //
                    // -- an earlier login form on this page already logged this person in with this submit
                    if (verifyResult.isRepeat && core.session.isAuthenticated && string.Equals(core.session.user.email, otpEmail, StringComparison.OrdinalIgnoreCase)) {
                        return "";
                    }
                    //
                    // -- find user by email
                    int userId = LoginByEmailOtpController.findUserIdByEmail(core.cpParent, otpEmail);
                    if (userId == 0) {
                        //
                        // -- no user found with this email, create a new user
                        var newUser = DbBaseModel.addDefault<PersonModel>(core.cpParent);
                        newUser.email = otpEmail;
                        newUser.name = otpEmail;
                        newUser.personTypeId = (int)PersonTypeEnum.Contact;
                        newUser.save(core.cpParent);
                        userId = newUser.id;
                    } else {
                        //
                        // -- block admin/developer OTP login
                        var otpUser = DbBaseModel.create<PersonModel>(core.cpParent, userId);
                        if (otpUser != null && (otpUser.admin || otpUser.developer)) {
                            return getLoginOtpCodeForm(core, otpEmail, "Admin and developer accounts require password login.");
                        }
                    }
                    //
                    // -- log in the user
                    AuthController.loginByIdWithMethod(core, core.session, userId, false, "otp");
                    return "";
                }
                if (processFormType == FormTypeLoginByEmailOtpResend) {
                    //
                    // -- resend OTP: invalidate existing codes, generate a new one, show the code form
                    string otpEmail = core.cpParent.Doc.GetText("email").Trim();
                    if (string.IsNullOrWhiteSpace(otpEmail)) {
                        return getLoginOtpEmailForm(core, "");
                    }
                    var otpResult = LoginByEmailOtpController.resendOtp(core.cpParent, otpEmail);
                    if (otpResult.rateLimited) {
                        return getLoginOtpCodeForm(core, otpEmail, "Too many code requests. Please wait before requesting another code.");
                    }
                    return getLoginOtpCodeForm(core, otpEmail, "", "A new access code has been sent to your email.");
                }
                if (processFormType == FormTypeLoginByEmailOtpCancel) {
                    //
                    // -- cancel OTP: invalidate existing codes and return to the email entry form
                    string otpEmail = core.cpParent.Doc.GetText("email").Trim();
                    if (!string.IsNullOrWhiteSpace(otpEmail)) {
                        LoginByEmailOtpController.invalidateOtp(core.cpParent, otpEmail);
                    }
                    return getLoginOtpEmailForm(core, "");
                }
                //
                // -- block bots from accessing method-based authentication forms
                if (core.session.visit.bot) {
                    return "<!-- login blocked -->";
                }
                //
                // -- check if the user clicked the "Login with Email Code" link
                //
                string requestMethod = core.docProperties.getText("method");
                if (allowLoginByEmailOtp && requestMethod == "loginbyemailotp") {
                    return getLoginOtpEmailForm(core, userErrorMessage);
                }
                //
                // -- get next auth workflow form
                //
                bool allowAutoLogin = core.siteProperties.getBoolean(sitePropertyName_AllowAutoLogin, false);
                bool allowEmailLogin = core.siteProperties.getBoolean(sitePropertyName_AllowEmailLogin, false);
                bool allowNoPasswordLogin = !blockNoPasswordMode && core.siteProperties.getBoolean(sitePropertyName_AllowNoPasswordLogin, false);
                //
                string layout;
                if (allowEmailLogin && allowNoPasswordLogin && allowAutoLogin) {
                    //
                    // -- email, no-password, auto
                    //
                    layout = LayoutController.getLayout(core.cpParent, "{4145AC0A-7FDC-44A1-9B4E-F11FA0EEFF4B}", "login email nopassword auto", "BaseAssets/login_email_nopassword_auto.html", "");
                } else if (allowEmailLogin && allowNoPasswordLogin && !allowAutoLogin) {
                    //
                    // -- email, no-password, no-auto
                    //
                    layout = LayoutController.getLayout(core.cpParent, "{3B0366A5-56CE-47D4-BD08-77DA8079A282}", "login email nopassword", "BaseAssets/login_email_nopassword.html", "");
                } else if (allowEmailLogin && !allowNoPasswordLogin && allowAutoLogin) {
                    //
                    // -- email, password, auto
                    //
                    layout = LayoutController.getLayout(core.cpParent, "{796BEA4D-9D0B-4D26-B96B-4CA31BEDDF55}", "login email password auto", "BaseAssets/login_email_password_auto.html", "");
                } else if (allowEmailLogin && !allowNoPasswordLogin && !allowAutoLogin) {
                    //
                    // -- email, password, no-auto
                    //
                    layout = LayoutController.getLayout(core.cpParent, "{C989B493-1A08-44C9-8980-054482AB897B}", "login email password", "BaseAssets/login_email_password.html", "");
                } else if (!allowEmailLogin && allowNoPasswordLogin && allowAutoLogin) {
                    //
                    // -- username, no-password, auto
                    //
                    layout = LayoutController.getLayout(core.cpParent, "{440338A7-6690-4664-8443-55B12B8ACB80}", "login username nopassword auto", "BaseAssets/login_username_nopassword_auto.html", "");
                } else if (!allowEmailLogin && allowNoPasswordLogin && !allowAutoLogin) {
                    //
                    // -- username, no-password, no-auto
                    //
                    layout = LayoutController.getLayout(core.cpParent, "{DB680883-1DF4-46B9-9A92-5D1CFB7F693A}", "login username nopassword", "BaseAssets/login_username_nopassword.html", "");
                } else if (!allowEmailLogin && !allowNoPasswordLogin && allowAutoLogin) {
                    //
                    // -- username, password, auto
                    //
                    layout = LayoutController.getLayout(core.cpParent, "{B26AD8CC-90DE-4AF0-9AD3-2A8511777C3C}", "login username password auto", "BaseAssets/login_username_password_auto.html", "");
                } else {
                    //
                    // -- username, password, no-auto
                    //
                    layout = LayoutController.getLayout(core.cpParent, "{1E9C7EA7-04E0-46BB-AA45-88387D9DFC69}", "login username password", "BaseAssets/login_username_password.html", "");
                }
                //
                // -- add user errors and template variables
                string loginLogoSrc = getLoginLogoUrl(core);
                layout = core.cpParent.Mustache.Render(layout, new { userError = userErrorMessage, allowLoginByEmailOtp, loginLogoSrc });
                layout += HtmlController.inputHidden("Type", FormTypeLogin);
                //
                // -- wrap in form that sumbits to the same request URL, to return to the same page after login
                string action = core.cpParent.Request.QueryString;
                //action = GenericController.modifyQueryString(action, "method", "");
                string result = HtmlController.form(core, layout, action);
                //
                // -- Password Form
                if (core.siteProperties.getBoolean("allowPasswordEmail", true)) {
                    result += PasswordRecoveryWorkflowController.getPasswordRecoveryForm(core);
                }
                //
                result = HtmlController.div(result, "ccLoginFormCon pt-4");
                if (string.IsNullOrWhiteSpace(result)) { return result; }
                string loginFormHtml = ""
                    + "<div style=\"width:100%;padding:50px 20px\">"
                    + "<div class=\"ccCon bg-light pt-0 pb-2\" style=\"max-width:400px;margin:0 auto 0 auto;border:1px solid #bbb;border-radius:5px;\">"
                    + result
                    + "</div>"
                    + "</div>";
                return wrapInSystemTemplate(core, loginFormHtml);
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Returns the OTP email entry form wrapped in the standard login container
        /// </summary>
        private static string getLoginOtpEmailForm(CoreController core, string userErrorMessage) {
            string loginLogoSrc = getLoginLogoUrl(core);
            string layout = LayoutController.getLayout(core.cpParent, layoutLoginOtpEmailGuid, layoutLoginOtpEmailName, layoutLoginOtpEmailCdnPathFilename, "");
            layout = core.cpParent.Mustache.Render(layout, new { userError = userErrorMessage, loginLogoSrc });
            layout += HtmlController.inputHidden("Type", FormTypeLoginByEmailOtpRequest);
            layout += "<div style=\"position:absolute;left:-9999px\" aria-hidden=\"true\"><input type=\"text\" name=\"website\" tabindex=\"-1\" autocomplete=\"off\" value=\"\"></div>";
            string action = core.cpParent.Request.QueryString;
            string result = HtmlController.form(core, layout, action);
            result = HtmlController.div(result, "ccLoginFormCon pt-4");
            string otpEmailFormHtml = ""
                + "<div style=\"width:100%;padding:50px 20px\">"
                + "<div class=\"ccCon bg-light pt-0 pb-2\" style=\"max-width:400px;margin:0 auto 0 auto;border:1px solid #bbb;border-radius:5px;\">"
                + result
                + "</div>"
                + "</div>";
            return wrapInSystemTemplate(core, otpEmailFormHtml);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Returns the OTP code verification form wrapped in the standard login container
        /// </summary>
        private static string getLoginOtpCodeForm(CoreController core, string otpEmail, string userErrorMessage) {
            return getLoginOtpCodeForm(core, otpEmail, userErrorMessage, "");
        }
        //
        //====================================================================================================
        /// <summary>
        /// Returns the OTP code verification form wrapped in the standard login container.
        /// userInfoMessage displays as a success alert (e.g. after resending a code).
        /// </summary>
        private static string getLoginOtpCodeForm(CoreController core, string otpEmail, string userErrorMessage, string userInfoMessage) {
            string loginLogoSrc = getLoginLogoUrl(core);
            string layout = LayoutController.getLayout(core.cpParent, layoutLoginOtpCodeGuid, layoutLoginOtpCodeName, layoutLoginOtpCodeCdnPathFilename, "");
            layout = core.cpParent.Mustache.Render(layout, new { userError = userErrorMessage, userInfo = userInfoMessage, otpEmail, loginLogoSrc });
            layout += HtmlController.inputHidden("Type", FormTypeLoginByEmailOtpVerify);
            string action = core.cpParent.Request.QueryString;
            string result = HtmlController.form(core, layout, action);
            result = HtmlController.div(result, "ccLoginFormCon pt-4");
            string otpCodeFormHtml = ""
                + "<div style=\"width:100%;padding:50px 20px\">"
                + "<div class=\"ccCon bg-light pt-0 pb-2\" style=\"max-width:400px;margin:0 auto 0 auto;border:1px solid #bbb;border-radius:5px;\">"
                + result
                + "</div>"
                + "</div>";
            return wrapInSystemTemplate(core, otpCodeFormHtml);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Returns the login logo URL with CDN path prefix, or empty string if not configured.
        /// </summary>
        private static string getLoginLogoUrl(CoreController core) {
            string loginLogoSrc = core.siteProperties.loginLogoSrc;
            if (string.IsNullOrEmpty(loginLogoSrc)) { return ""; }
            return $"{core.cpParent.Http.CdnFilePathPrefix}{loginLogoSrc}";
        }
        //
        //====================================================================================================
        /// <summary>
        /// If a system page template is configured, wrap the login HTML inside that template.
        /// If no template is configured (default), return the login HTML unchanged.
        /// </summary>
        internal static string wrapInSystemTemplate(CoreController core, string loginHtml) {
            int templateId = core.siteProperties.systemPageTemplateId;
            if (templateId == 0) { return loginHtml; }
            var template = DbBaseModel.create<PageTemplateModel>(core.cpParent, templateId);
            if (template == null) { return loginHtml; }
            string templateHtml = template.bodyHTML;
            if (string.IsNullOrEmpty(templateHtml)) { return loginHtml; }
            //
            // -- add template head tags
            core.html.addStructuredData(template.StructuredData, "system page template structured data");
            core.html.addHeadTag(template.OtherHeadTags, "system page template head tags");
            //
            // -- execute template dependencies (required addons that provide stylesheets, scripts, etc.)
            var executeContext = new CPUtilsBaseClass.addonExecuteContext {
                addonType = CPUtilsBaseClass.addonContext.ContextTemplate,
                isDependency = false
            };
            bool useRulesStore = !core.serverConfig.disableAddonRulesCache;
            List<AddonModel> templateAddonList = useRulesStore
                ? core.cacheRuntime.addonRulesCache.getTemplateAddonList(core, templateId)
                : AddonModel.createList_templateDependencies(core.cpParent, templateId);
            foreach (AddonModel addon in templateAddonList) {
                executeContext.errorContextMessage = $"executing system page template dependency [{addon.name}]";
                core.addon.executeDependency(addon, executeContext);
            }
            //
            // -- Mustache dataset addon (if configured)
            if (template.mustacheDataSetAddonId > 0) {
                string dataSetJson = core.addon.execute(template.mustacheDataSetAddonId, new CPUtilsBaseClass.addonExecuteContext {
                    addonType = CPUtilsBaseClass.addonContext.ContextTemplate
                });
                if (!string.IsNullOrWhiteSpace(dataSetJson)) {
                    try {
                        object dataSet = Newtonsoft.Json.JsonConvert.DeserializeObject(dataSetJson);
                        if (dataSet != null) {
                            templateHtml = ContentRenderController.renderMustacheProtectContentCommands(core, templateHtml, dataSet);
                        }
                    } catch (Newtonsoft.Json.JsonException) {
                        //
                        // -- addon returned non-JSON content, skip Mustache rendering
                    }
                }
            }
            //
            // -- render template HTML (executes addons embedded in template)
            string renderedTemplate = ContentRenderController.renderHtmlForWeb(
                core, templateHtml, "Page Templates", template.id, 0,
                $"{core.webServer.requestProtocol}{core.webServer.requestDomain}",
                0, CPUtilsBaseClass.addonContext.ContextTemplate);
            //
            // -- replace content placeholder with login form
            if (renderedTemplate.IndexOf(fpoContentBox) != -1) {
                renderedTemplate = GenericController.strReplace(renderedTemplate, fpoContentBox, loginHtml);
            } else {
                renderedTemplate = loginHtml + renderedTemplate;
            }
            return renderedTemplate;
        }
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }
}
