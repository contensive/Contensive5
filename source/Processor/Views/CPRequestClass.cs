
using System;
using System.Collections.Generic;
using Contensive.Models.Db;
using Contensive.Processor.Controllers;
using Contensive.Processor.Models.Domain;
using System.Net.Http.Headers;

namespace Contensive.Processor {
    /// <summary>
    /// request
    /// </summary>
    public class CPRequestClass : BaseClasses.CPRequestBaseClass, IDisposable {
        /// <summary>
        /// dependencies
        /// </summary>
        private readonly CPClass cp;
        //
        //====================================================================================================
        /// <summary>
        /// construct
        /// </summary>
        /// <param name="cp"></param>
        public CPRequestClass(CPClass cp) {
            this.cp = cp;
        }
        //
        //====================================================================================================
        /// <summary>
        /// request browser string
        /// </summary>
        public override string Browser {
            get {
                // -- page cache detector (B3): per-visitor value read while armed
                cp?.core?.doc?.pageCacheBlock("cp.Request.Browser read");
                return cp.core.webServer.requestBrowser;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// true if the browser is recognized mobile
        /// </summary>
        public override bool BrowserIsMobile {
            get {
                return cp.core.session.visit.mobile;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// get the request cookie value
        /// </summary>
        /// <param name="CookieName"></param>
        /// <returns></returns>
        public override string Cookie(string CookieName) {
            // -- page cache detector (B3): request cookie read while armed
            cp?.core?.doc?.pageCacheBlock($"cp.Request.Cookie read [{CookieName}]");
            if (!cp.core.webServer.requestCookies.ContainsKey(CookieName)) { return ""; }
            return cp.core.webServer.requestCookies[CookieName].value;
        }
        //
        //====================================================================================================
        /// <summary>
        /// return a url encoded string that includes the simple name value pairs for all request cookies
        /// </summary>
        /// <returns></returns>
        public override string CookieString {
            get {
                // -- page cache detector (B3): per-visitor value read while armed
                cp?.core?.doc?.pageCacheBlock("cp.Request.CookieString read");
                string returnCookies = "";
                foreach (KeyValuePair<string,HttpContextRequestCookie> kvp in cp.core.webServer.httpContext.Request.Cookies) {
                    returnCookies += "&" + GenericController.encodeRequestVariable(kvp.Key) + "=" + GenericController.encodeRequestVariable(kvp.Value.Value);
                }
                if (returnCookies.Length > 0) {
                    returnCookies = returnCookies.Substring(1);
                }
                return returnCookies;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// request form in a querystring form
        /// </summary>
        public override string Form {
            get {
                return Controllers.GenericController.convertNameValueDictToREquestString(cp.core.webServer.requestForm);
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// The form key=value pairs as a dictionary
        /// </summary>
        public override Dictionary<string, string> FormDictionary {
            get {
                return cp.core.webServer.requestForm ?? new Dictionary<string, string>();
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// The request querystring, to be used for actions
        /// </summary>
        public override string FormAction {
            get {
                return cp.core.webServer.requestFormActionURL;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// get property
        /// </summary>
        /// <param name="RequestName"></param>
        /// <returns></returns>
        public override bool GetBoolean(string RequestName) {
            return cp.core.docProperties.getBoolean(RequestName);
        }
        //
        //====================================================================================================
        /// <summary>
        /// get property
        /// </summary>
        /// <param name="RequestName"></param>
        /// <returns></returns>
        public override DateTime GetDate(string RequestName) {
            return cp.core.docProperties.getDate(RequestName);
        }
        //
        //====================================================================================================
        /// <summary>
        /// get property
        /// </summary>
        /// <param name="RequestName"></param>
        /// <returns></returns>
        public override int GetInteger(string RequestName) {
            return cp.core.docProperties.getInteger(RequestName);
        }
        //
        //====================================================================================================
        /// <summary>
        /// get property
        /// </summary>
        /// <param name="RequestName"></param>
        /// <returns></returns>
        public override double GetNumber(string RequestName) {
            return cp.core.docProperties.getNumber(RequestName);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Deprecated. Use GetTextSafe() for user-facing content, or GetTextUnsafe() for raw/trusted values.
        /// </summary>
        /// <param name="RequestName"></param>
        /// <returns></returns>
        public override string GetText(string RequestName) {
            return GetTextUnsafe(RequestName);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Return a value for a key=value pair as raw, unsanitized text.
        /// No HTML encoding or sanitization is performed. Use this only when the value is trusted
        /// or when raw HTML is intentionally required.
        /// </summary>
        /// <param name="RequestName"></param>
        /// <returns></returns>
        public override string GetTextUnsafe(string RequestName) {
            return cp.core.docProperties.getText(RequestName);
        }
        //
        //====================================================================================================
        /// <summary>
        /// get a value as string, but encode it for safe display on a page.
        /// This is the value to use for any user input that might include html or script content, to protect against XSS attacks.
        /// If you want the raw value, use GetTextUnsafe
        /// </summary>
        /// <param name="RequestName"></param>
        /// <returns></returns>
        public override string GetTextSafe(string RequestName) {
            return HtmlController.sanitizeUserHtml(cp.core.docProperties.getText(RequestName));
        }
        //
        //====================================================================================================
        /// <summary>
        /// The domain used on the request
        /// </summary>
        public override string Host {
            get {
                return cp.core.webServer.requestDomain;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// legacy server variable with no internal use
        /// </summary>
        public override string HTTPAccept {
            get {
                // -- page cache detector (B3): per-visitor value read while armed
                cp?.core?.doc?.pageCacheBlock("cp.Request.HTTPAccept read");
                if ((cp.core.webServer.httpContext == null) || (cp.core.webServer.httpContext.Request == null) || (cp.core.webServer.httpContext.Request.ServerVariables == null)) { return ""; }
                if (!cp.core.webServer.httpContext.Request.ServerVariables.ContainsKey("HTTP_ACCEPT")) { return ""; }
                return cp.core.webServer.httpContext.Request.ServerVariables["HTTP_ACCEPT"];
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// legacy server variable with no internal use
        /// </summary>
        public override string HTTPAcceptCharset {
            get {
                // -- page cache detector (B3): per-visitor value read while armed
                cp?.core?.doc?.pageCacheBlock("cp.Request.HTTPAcceptCharset read");
                if ((cp.core.webServer.httpContext == null) || (cp.core.webServer.httpContext.Request == null) || (cp.core.webServer.httpContext.Request.ServerVariables == null)) { return ""; }
                if (!cp.core.webServer.httpContext.Request.ServerVariables.ContainsKey("HTTP_ACCEPT_CHARSET")) { return ""; }
                return cp.core.webServer.httpContext.Request.ServerVariables["HTTP_ACCEPT_CHARSET"];
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// legacy server variable with no internal use
        /// </summary>
        public override string HTTPProfile {
            get {
                // -- page cache detector (B3): per-visitor value read while armed
                cp?.core?.doc?.pageCacheBlock("cp.Request.HTTPProfile read");
                if ((cp.core.webServer.httpContext == null) || (cp.core.webServer.httpContext.Request == null) || (cp.core.webServer.httpContext.Request.ServerVariables == null)) { return ""; }
                if (!cp.core.webServer.httpContext.Request.ServerVariables.ContainsKey("HTTP_PROFILE")) { return ""; }
                return cp.core.webServer.httpContext.Request.ServerVariables["HTTP_PROFILE"];
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// legacy server variable with no internal use
        /// </summary>
        public override string HTTPXWapProfile {
            get {
                // -- page cache detector (B3): per-visitor value read while armed
                cp?.core?.doc?.pageCacheBlock("cp.Request.HTTPXWapProfile read");
                if ((cp.core.webServer.httpContext == null) || (cp.core.webServer.httpContext.Request == null) || (cp.core.webServer.httpContext.Request.ServerVariables == null)) { return ""; }
                if (!cp.core.webServer.httpContext.Request.ServerVariables.ContainsKey("HTTP_X_WAP_PROFILE")) { return ""; }
                return cp.core.webServer.httpContext.Request.ServerVariables["HTTP_X_WAP_PROFILE"];
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// legacy server variable with no internal use
        /// </summary>
        public override string Language {
            get {
                // -- page cache detector (B3): per-visitor value read while armed
                cp?.core?.doc?.pageCacheBlock("cp.Request.Language read");
                if (cp.core.session.userLanguage == null) { return ""; }
                LanguageModel userLanguage = DbBaseModel.create<LanguageModel>(cp, cp.core.session.user.languageId);
                if (userLanguage != null) { return userLanguage.name; }
                return "English";
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// wrapper around protected webServer property
        /// </summary>
        public override string Link {
            get {
                // -- page cache detector (F2): the request url can carry text the cache key does not (an encoded '#')
                cp?.core?.doc?.pageCacheBlock("cp.Request.Link read");
                return cp.core.webServer.requestUrl;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// wrapper around protected webServer property
        /// </summary>
        public override string LinkForwardSource {
            get {
                // -- page cache detector (S4 M1): the raw requested url, including any query text, read while armed
                cp?.core?.doc?.pageCacheBlock("cp.Request.LinkForwardSource read");
                return cp.core.webServer.requestLinkForwardSource;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// wrapper around protected webServer property
        /// </summary>
        public override string LinkSource {
            get {
                // -- page cache detector (S4 M1): the raw requested url, including any query text, read while armed
                cp?.core?.doc?.pageCacheBlock("cp.Request.LinkSource read");
                return cp.core.webServer.requestUrlSource;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// wrapper around protected webServer property
        /// </summary>
        public override string Page {
            get {
                // -- page cache detector (F2): see Link
                cp?.core?.doc?.pageCacheBlock("cp.Request.Page read");
                return cp.core.webServer.requestPage;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// wrapper around protected webServer property
        /// </summary>
        public override string Path {
            get {
                // -- page cache detector (F2): see Link
                cp?.core?.doc?.pageCacheBlock("cp.Request.Path read");
                return cp.core.webServer.requestPath;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// wrapper around protected webServer property
        /// </summary>
        public override string PathPage {
            get {
                return cp.core.webServer.requestPathPage;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// wrapper around protected webServer property
        /// </summary>
        public override string Protocol {
            get {
                return cp.core.webServer.requestProtocol;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// wrapper around protected webServer property
        /// </summary>
        public override string QueryString {
            get {
                return cp.core.webServer.requestQueryString;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// The querystring key=value pairs as a dictionary
        /// </summary>
        public override Dictionary<string, string> QueryStringDictionary {
            get {
                if (cp.core.webServer.httpContext?.Request?.QueryString == null) { return new Dictionary<string, string>(); }
                return cp.core.webServer.httpContext.Request.QueryString;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// The request headers as a dictionary
        /// </summary>
        public override Dictionary<string, string> HeadersDictionary {
            get {
                // -- page cache detector (B3): per-visitor value read while armed
                cp?.core?.doc?.pageCacheBlock("cp.Request.HeadersDictionary read");
                return cp.core.webServer.requestHeaders ?? new Dictionary<string, string>();
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// wrapper around protected webServer property
        /// </summary>
        public override string Referer {
            get {
                // -- page cache detector (B3): per-visitor value read while armed
                cp?.core?.doc?.pageCacheBlock("cp.Request.Referer read");
                return cp.core.webServer.requestReferer;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// wrapper around protected webServer property
        /// </summary>
        public override string RemoteIP {
            get {
                // -- page cache detector (B3): per-visitor value read while armed
                cp?.core?.doc?.pageCacheBlock("cp.Request.RemoteIP read");
                return cp.core.webServer.requestRemoteIP;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// wrapper around protected webServer property
        /// </summary>
        public override bool Secure {
            get {
                return cp.core.webServer.requestSecure;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// legacy property not supported in the webserver
        /// </summary>
        public override string Body {
            get {
                // -- page cache detector (B3): per-visitor value read while armed
                cp?.core?.doc?.pageCacheBlock("cp.Request.Body read");
                if ((cp.core.webServer.httpContext == null) || (cp.core.webServer.httpContext.Request == null)) { return ""; }
                return cp.core.webServer.httpContext.Request.requestBody;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// wrapper around protected webServer property
        /// </summary>
        public override string ContentType {
            get {
                return cp.core.webServer.requestContentType;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// legacy property. true if form or querystring includes this property
        /// </summary>
        /// <param name="RequestName"></param>
        /// <returns></returns>
        public override bool OK(string RequestName) {
            if (cp.core.webServer.httpContext.Request.QueryString.ContainsKey(RequestName)) { return true; }
            if (cp.core.webServer.httpContext.Request.Form.ContainsKey(RequestName)) { return true; }
            return false;
        }
        //
        // deprecated
        //====================================================================================================
        /// <summary>
        /// deprecated, return false
        /// </summary>
        [Obsolete]
        public override bool BrowserIsIE { get { return false; } }
        /// <summary>
        /// deprecated, return false
        /// </summary>
        [Obsolete]
        public override bool BrowserIsMac { get { return false; } }
        /// <summary>
        /// deprecated, return false
        /// </summary>
        [Obsolete]
        public override bool BrowserIsWindows { get { return false; } }
        /// <summary>
        /// deprecated, return false
        /// </summary>
        [Obsolete]
        public override string BrowserVersion { get { return ""; } }
        //
        #region  IDisposable Support 
        //
        //====================================================================================================
        // dispose
        protected virtual void Dispose(bool disposing_req) {
            if (!this.disposed_req) {
                if (disposing_req) {
                    //
                    // call .dispose for managed objects
                    //
                }
                //
                // Add code here to release the unmanaged resource.
                //
            }
            this.disposed_req = true;
        }
        protected bool disposed_req;
        // Do not change or add Overridable to these methods.
        // Put cleanup code in Dispose(ByVal disposing As Boolean).
        public void Dispose() {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        ~CPRequestClass() {
            Dispose(false);


        }
        #endregion
    }
}