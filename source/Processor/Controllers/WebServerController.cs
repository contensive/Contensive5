
using Contensive.BaseClasses;
using Contensive.Exceptions;
using Contensive.Models.Db;
using Contensive.Processor.Models.Domain;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using static Contensive.Processor.Constants;
using static Contensive.Processor.Controllers.GenericController;

namespace Contensive.Processor.Controllers {
    /// <summary>
    /// Code dedicated to processing webserver (iis for windows) input and output. lazy Constructed. (see coreHtmlClass for html processing)
    /// What belongs here is everything that would have to change if we converted to apache
    /// </summary>
    public class WebServerController {
        //
        //
        //====================================================================================================
        // enum this, not consts --  https://en.wikipedia.org/wiki/List_of_HTTP_status_codes
        public static class httpResponseStatus {
            public const string OK = "200 OK";
            public const string Created = "201 Created";
            public const string Accepted = "202 Accepted";
            public const string NoContent = "204 No Content";
            public const string MovedPermanently = "301 Moved Permanently";
            public const string MovedTemporarily_Found = "302 Found";
            public const string NotModified = "304 Not Modified";
            public const string BadRequest = "400 Bad Request";
            public const string Unauthorized = "401 Unauthorized";
            public const string Forbidden = "403 Forbidden";
            public const string NotFound = "404 Not Found";
            public const string InternalServerError = "500 Internal Server Error";
        }
        //
        //====================================================================================================
        //
        private CoreController core { get; }
        //
        //====================================================================================================
        /// <summary>
        /// Ths object passes in the request AND passes out the response
        /// </summary>
        public HttpContextModel httpContext { get; } = null;
        //
        // ====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        /// <param name="core"></param>
        public WebServerController(CoreController core, HttpContextModel httpContext) {
            this.core = core;
            this.httpContext = httpContext;
            //
            // -- must have valid context, else non http 
            if (httpContext == null) { return; }
            if (!core.appConfig.appStatus.Equals(BaseModels.AppConfigBaseModel.AppStatusEnum.ok)) { return; }
            //
            LogController.logShortLine("initHttpContext, enter", BaseClasses.CPLogBaseClass.LogLevel.Trace);
            //
            // -- initialize doc properties from httpContext
            requestHeaders = httpContext.Request.Headers;
            requestForm = httpContext.Request.Form;
            var httpContextRequest = httpContext.Request;
            var coreDocProperties = core.docProperties;
            // -- 240407, this can be removed
            foreach (KeyValuePair<string, string> kvp in httpContextRequest.ServerVariables) {
                coreDocProperties.setProperty(kvp.Key, kvp.Value, DocPropertyModel.DocPropertyTypesEnum.serverVariable);
            }
            // -- /240407
            foreach (KeyValuePair<string, string> kvp in httpContextRequest.Headers) {
                coreDocProperties.setProperty(kvp.Key, kvp.Value, DocPropertyModel.DocPropertyTypesEnum.header);
            }
            foreach (KeyValuePair<string, string> kvp in httpContextRequest.QueryString) {
                coreDocProperties.setProperty(kvp.Key, kvp.Value, DocPropertyModel.DocPropertyTypesEnum.queryString);
            }
            foreach (KeyValuePair<string, string> kvp in httpContextRequest.Form) {
                coreDocProperties.setProperty(kvp.Key, kvp.Value, DocPropertyModel.DocPropertyTypesEnum.form);
            }
            //
            // -- add uploaded files to docproperties. windowsTempFiles should be disposed by parent object who created them and provided the context
            foreach (DocPropertyModel fileProperty in httpContextRequest.Files) {
                coreDocProperties.setProperty(fileProperty.name, fileProperty);
            }
            //
            // -- setup response 
            responseContentType = "text/html";
            //
            //   javascript cookie detect on page1 of all visits
            string CookieDetectKey = coreDocProperties.getText(rnCookieDetect);
            if (!string.IsNullOrEmpty(CookieDetectKey)) {
                //
                SecurityController.TokenData visitToken = SecurityController.decodeToken(core, CookieDetectKey);
                if (visitToken.id != 0) {
                    core.db.executeNonQuery("update ccvisits set CookieSupport=1 where id=@id", new Dictionary<string, object> { { "@id", visitToken.id } });
                    core.doc.continueProcessing = false;
                    return;
                }
            }
            //
            // -- assign domain
            // -- uses a cached dictionary of all domains keyed by name, invalidated when ccdomains table changes
            // -- if requested domain not found, falls back to wildcard "*" domain
            core.domain = DomainModel.getDomainForRequest(core.cpParent, requestDomain);
            //
            // -- verify domain has a root page, create one if missing
            if (core.domain.rootPageId == 0) {
                var landingPage = DbBaseModel.addDefault<PageContentModel>(core.cpParent, ContentMetadataModel.getDefaultValueDict(core, PageContentModel.tableMetadata.contentName));
                landingPage.name = $"{defaultLandingPageName} ({core.domain.name})";
                landingPage.copyfilename.content = landingPageDefaultHtml;
                landingPage.save(core.cpParent);
                core.domain.rootPageId = landingPage.id;
                core.domain.save(core.cpParent);
                logger.Warn($"{core.logCommonMessage}, domain [{core.domain.name}] had no root page, created page [{landingPage.id}] [{landingPage.name}]");
            }
            //
            // -- act on domain
            if (!core.domain.visited) {
                //
                // set visited true
                //
                core.db.executeNonQuery("update ccdomains set visited=1 where id=@id", new Dictionary<string, object> { { "@id", core.domain.id } });
                core.cache.invalidate("domainContentList");
            }
            if (core.domain.typeId == 1) {
                //
                // normal domain, leave it
                //
            } else if (GenericController.strInstr(1, requestPathPage, "/" + core.appConfig.adminRoute, 1) != 0) {
                //
                // forwarding does not work in the admin site
                //
            } else if (core.domain.typeId.Equals(2) && !string.IsNullOrEmpty(core.domain.forwardUrl)) {
                //
                // forward to a URL
                if (GenericController.strInstr(1, core.domain.forwardUrl, "://") == 0) {
                    core.domain.forwardUrl = "http://" + core.domain.forwardUrl;
                }
                redirect(core.domain.forwardUrl, "Forwarding to [" + core.domain.forwardUrl + "] because the current domain [" + requestDomain + "] is in the domain content set to forward to this URL", false, false, false);
                return;
            } else if ((core.domain.typeId == 3) && (core.domain.forwardDomainId != 0) && (core.domain.forwardDomainId != core.domain.id)) {
                //
                // forward to a replacement domain
                //
                string forwardDomain = MetadataController.getRecordName(core, "domains", core.domain.forwardDomainId);
                if (!string.IsNullOrEmpty(forwardDomain)) {
                    int pos = requestUrlSource.IndexOf(requestDomain, StringComparison.InvariantCultureIgnoreCase);
                    if (pos > 0) {
                        core.domain.forwardUrl = requestUrlSource.left(pos) + forwardDomain + requestUrlSource.Substring((pos + requestDomain.Length));
                        redirect(core.domain.forwardUrl, "Forwarding to [" + core.domain.forwardUrl + "] because the current domain [" + requestDomain + "] is in the domain content set to forward to this replacement domain", false, false, false);
                        return;
                    }
                }
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// request port
        /// </summary>
        public int requestPort {
            get {
                if ((httpContext == null) || (httpContext.Request == null) || (httpContext.Request.Url == null)) { return 0; }
                if (_requestPort == null) {
                    _requestPort = httpContext.Request.Url.Port;
                }
                return (int)_requestPort;
            }
        }
        private int? _requestPort = null;
        //
        // ====================================================================================================
        /// <summary>
        /// The path and page of the current request, without the leading slash which comes from the appRootPath
        /// </summary>
        public string requestPathPage {
            get {
                if (!string.IsNullOrEmpty(_requestPathPage)) { return _requestPathPage; }
                if (httpContext?.Request == null) { return "/"; }
                if (!string.IsNullOrEmpty(httpContext.Request.RawUrl)) {
                    try {
                        string[] pathPage = httpContext.Request.RawUrl.Split('?');
                        pathPage = pathPage[0].Split('#');
                        _requestPathPage = pathPage[0];
                        return _requestPathPage;
                    } catch (Exception) {
                        //
                    }
                }
                if (httpContext.Request.ServerVariables == null) { return "/"; }
                _requestPathPage = httpContext.Request.ServerVariables.ContainsKey("SCRIPT_NAME") ? httpContext.Request.ServerVariables["SCRIPT_NAME"] : "/";
                return _requestPathPage;
            }
        }
        private string _requestPathPage;
        //
        // ====================================================================================================
        // todo convert request variables on-demand pattern.
        /// <summary>
        /// The refering URL
        /// </summary>
        public string requestReferrer {
            get {
                if ((httpContext == null) || (httpContext.Request == null) || (httpContext.Request.ServerVariables == null)) { return string.Empty; }
                return (httpContext.Request.ServerVariables.ContainsKey("HTTP_REFERER")) ? httpContext.Request.ServerVariables["HTTP_REFERER"] : "";
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// The domain part of the current request URL
        /// </summary>
        public string requestDomain {
            get {
                if (local_requestDomain != null) { return local_requestDomain; }
                //
                if ((httpContext == null) || (httpContext.Request == null) || (httpContext.Request.ServerVariables == null)) {
                    local_requestDomain = "";
                    return local_requestDomain;
                }
                //
                local_requestDomain = httpContext.Request.ServerVariables.ContainsKey("SERVER_NAME") ? httpContext.Request.ServerVariables["SERVER_NAME"] : "";
                return local_requestDomain;
            }
        }
        private string local_requestDomain = null;
        //
        // ====================================================================================================
        /// <summary>
        /// The HTTP method of the current request in upper case (GET, POST, HEAD, ...), or empty when unknown (no http context, or the host did not provide it).
        /// Read from the REQUEST_METHOD server variable only, never from doc properties: request headers are copied into
        /// doc properties after server variables, so a header named REQUEST_METHOD would overwrite a doc property of the same name.
        /// IIS copies all server variables (including REQUEST_METHOD); the WebApi host adds REQUEST_METHOD in ConfigurationClass.buildContext.
        /// </summary>
        public string requestMethod {
            get {
                if (local_requestMethod != null) { return local_requestMethod; }
                local_requestMethod = getRequestMethod(httpContext);
                return local_requestMethod;
            }
        }
        private string local_requestMethod = null;
        //
        // ====================================================================================================
        /// <summary>
        /// The HTTP method from the REQUEST_METHOD server variable of a request context, upper case, or empty when not available.
        /// Pure function (no core access) so both hosts' context shapes can be unit tested.
        /// </summary>
        /// <param name="httpContext"></param>
        /// <returns></returns>
        public static string getRequestMethod(HttpContextModel httpContext) {
            var serverVariables = httpContext?.Request?.ServerVariables;
            if (serverVariables == null) { return string.Empty; }
            if (!serverVariables.TryGetValue("REQUEST_METHOD", out string method) || string.IsNullOrWhiteSpace(method)) { return string.Empty; }
            return method.Trim().ToUpperInvariant();
        }
        //
        // ====================================================================================================
        /// <summary>
        /// true if the current request is secure
        /// </summary>
        public bool requestSecure {
            get {
                if (local_requestSecure != null) { return (bool)local_requestSecure; }
                //
                if ((httpContext == null) || (httpContext.Request == null) || (httpContext.Request.ServerVariables == null)) {
                    local_requestSecure = false;
                    return false;
                }
                var serverVariables = httpContext.Request.ServerVariables;
                local_requestSecure = serverVariables.ContainsKey("SERVER_PORT_SECURE") && getBoolean(serverVariables["SERVER_PORT_SECURE"]);
                return (bool)local_requestSecure;
            }
        }
        private bool? local_requestSecure = null;
        //
        // ====================================================================================================
        /// <summary>
        /// The client's IP address. Uses REMOTE_ADDR by default (the TCP connection IP, which cannot be spoofed).
        /// When AbuseDetect_TrustForwardedFor is true (site is behind a reverse proxy or CDN),
        /// uses the first IP from X-Forwarded-For instead.
        /// </summary>
        public string requestRemoteIP {
            get {
                if (httpContext?.Request?.ServerVariables == null) { return string.Empty; }
                if (core.siteProperties.getBoolean("AbuseDetect_TrustForwardedFor", false)
                    && httpContext.Request.ServerVariables.ContainsKey("HTTP_X_FORWARDED_FOR")) {
                    string forwardedFor = httpContext.Request.ServerVariables["HTTP_X_FORWARDED_FOR"];
                    if (!string.IsNullOrEmpty(forwardedFor)) {
                        return forwardedFor.Split(',')[0].Trim();
                    }
                }
                if (httpContext.Request.ServerVariables.ContainsKey("REMOTE_ADDR")) { return httpContext.Request.ServerVariables["REMOTE_ADDR"]; }
                return "";
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Legacy property - the browser
        /// </summary>
        public string requestBrowser {
            get {
                if ((httpContext == null) || (httpContext.Request == null) || (httpContext.Request.ServerVariables == null)) { return string.Empty; }
                return (httpContext.Request.ServerVariables.ContainsKey("HTTP_USER_AGENT")) ? httpContext.Request.ServerVariables["HTTP_USER_AGENT"] : "";
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// The QueryString of the current URI
        /// </summary>
        public string requestQueryString {
            get {
                if (_requestQueryString != null) { return _requestQueryString; }
                if ((httpContext == null) || (httpContext.Request == null) || (httpContext.Request.QueryString == null)) { return string.Empty; }
                _requestQueryString = "";
                string delimiter = "";
                foreach (var qsPair in httpContext.Request.QueryString) {
                    _requestQueryString += delimiter + qsPair.Key + "=" + qsPair.Value;
                    delimiter = "&";
                }
                return _requestQueryString;
            }
        }
        private string _requestQueryString { get; set; } = null;
        //
        // ====================================================================================================
        /// <summary>
        /// The url as it was requested. if the url is a route, this is the original route call and requestUrl is the path it is routed to.
        /// </summary>
        public string requestUrlSource {
            get {
                if (_requestUrlSource != null) { return _requestUrlSource; }
                if ((httpContext == null) || (httpContext.Request == null) || (httpContext.Request.Url == null)) { return string.Empty; }
                _requestUrlSource = httpContext.Request.Url.AbsoluteUri;
                return _requestUrlSource;
            }
        }
        private string _requestUrlSource = null;
        //
        // ====================================================================================================
        /// <summary>
        /// source Url
        /// </summary>
        public string requestLinkForwardSource {
            get {
                if ((httpContext == null) || (httpContext.Request == null) || (httpContext.Request.Url == null)) { return string.Empty; }
                _requestUrlSource = httpContext.Request.Url.AbsoluteUri;
                return _requestUrlSource;
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// if true, viewing saved with this property
        /// </summary>
        public bool pageExcludeFromAnalytics {
            get {
                return _pageExcludeFromAnalytics;
            }
            set {
                _pageExcludeFromAnalytics = value;
            }
        }
        private bool _pageExcludeFromAnalytics = false;
        //
        // ====================================================================================================
        /// <summary>
        /// Request Referer
        /// </summary>
        public string requestPageReferer {
            get {
                return requestReferer;
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Request Referer
        /// </summary>
        public string requestReferer {
            get {
                if ((httpContext == null) || (httpContext.Request == null) || (httpContext.Request.UrlReferrer == null)) { return string.Empty; }
                return httpContext.Request.UrlReferrer.AbsoluteUri;
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// The Action for all internal forms, if not set, default
        /// </summary>
        public string requestFormActionURL {
            get {
                if (!string.IsNullOrEmpty(_serverFormActionURL)) { return _serverFormActionURL; }
                requestFormActionURL = requestProtocol + requestDomain + requestPath + requestPage;
                return _serverFormActionURL;
            }
            set {
                _serverFormActionURL = value;
            }
        }
        private string _serverFormActionURL;
        //
        // ====================================================================================================
        /// <summary>
        /// string to prefix a content watch link. protocol + domain + "/"
        /// </summary>
        public string requestContentWatchPrefix {
            get {
                return requestProtocol + requestDomain + "/";
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// The protocol used in the current quest
        /// </summary>
        public string requestProtocol {
            get {
                return (requestSecure) ? "https://" : "http://";
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// The executed script. If the url is a route, requestUrlSource is the route and requestUrl is the script page that was run
        /// </summary>
        public string requestUrl {
            get {
                if (string.IsNullOrEmpty(_requestUrl)) {
                    _requestUrl = requestProtocol
                        + requestDomain
                        + (requestSecure && requestPort.Equals(443) ? "" : ((!requestSecure) && requestPort.Equals(80) ? "" : (":" + requestPort)))
                        + requestPath
                        + requestPage
                        + ((string.IsNullOrWhiteSpace(requestQueryString)) ? "" : "?" + requestQueryString);
                }
                return _requestUrl;
            }
        }
        private string _requestUrl = null;
        //
        // ====================================================================================================
        /// <summary>
        /// The path between the requestDomain and the requestPage. NOTE - breaking change: this used to follow appRootPath and never started with /
        /// </summary>
        public string requestPath {
            get {
                if (_requestPath != null) { return _requestPath; }
                if ((httpContext == null) || (httpContext.Request == null) || (httpContext.Request.Url == null)) { return "/"; }
                var segments = splitUrl(httpContext.Request.Url.AbsoluteUri);
                _requestPath = segments.unixPath;
                return _requestPath;
            }
        }
        private string _requestPath = null;
        //
        // ====================================================================================================
        /// <summary>
        /// The page or script name, typicall index.html or default.aspx or myPage.aspx
        /// </summary>
        public string requestPage {
            get {
                if (_requestPage != null) { return _requestPage; }
                if ((httpContext == null) || (httpContext.Request == null) || (httpContext.Request.Url == null)) { return string.Empty; }
                var segments = splitUrl(httpContext.Request.Url.AbsoluteUri);
                _requestPage = segments.filename;
                return _requestPage;
            }
        }
        private string _requestPage = null;
        //
        // ====================================================================================================
        /// <summary>
        /// The URL to the root of the secure area for this site
        /// </summary>
        public string requestSecureURLRoot {
            get {
                return "https://" + requestDomain + "/";
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public Dictionary<string, CookieClass> requestCookies {
            get {
                if (_requestCookies != null) { return _requestCookies; }
                _requestCookies = new Dictionary<string, CookieClass>();
                if (httpContext?.Request?.Cookies == null) { return _requestCookies; }
                //
                // -- add httpContet request cookies to the local simple name/value request cookies ConcurrentDictionary
                foreach (var kvp in httpContext.Request.Cookies) {
                    if (!_requestCookies.ContainsKey(kvp.Key)) {
                        //
                        // -- do not allow duplicate keys
                        _requestCookies.Add(kvp.Key, new CookieClass { name = kvp.Key, value = kvp.Value.Value });
                    }
                }
                return _requestCookies;
            }
        }
        private Dictionary<string, CookieClass> _requestCookies = null;
        //
        // ====================================================================================================
        /// <summary>
        /// return a cookie value. return empty if cookie is not present.
        /// </summary>
        /// <param name="cookieName"></param>
        /// <returns></returns>
        public string requestCookie(string cookieName) {
            //
            LogController.log(core, "WebServerController.requestCookie, key [" + cookieName + "]", BaseClasses.CPLogBaseClass.LogLevel.Trace);
            //
            if (!requestCookies.ContainsKey(cookieName)) { return ""; }
            //
            LogController.log(core, "WebServerController.requestCookie, ContainsKey true", BaseClasses.CPLogBaseClass.LogLevel.Trace);
            //
            return requestCookies[cookieName].value;
        }
        //
        // ====================================================================================================
        /// <summary>
        /// The content type of the request
        /// </summary>
        public string requestContentType {
            get {
                if (_requestContentType != null) { return _requestContentType; }
                if ((httpContext == null) || (httpContext.Request == null)) { return ""; }
                _requestContentType = httpContext.Request.ContentType;
                return _requestContentType;
            }
        }
        private string _requestContentType = null;
        //
        // ====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public Dictionary<string, string> requestHeaders { get; }
        //
        // ====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public Dictionary<string, string> requestForm { get; }
        //
        //=======================================================================================
        /// <summary>
        /// Deprecated. IIS Reset is no longer supported. Use recycle() instead.
        /// </summary>
        [Obsolete("IISReset is no longer supported. Use recycle() to restart the application pool.", false)]
        public void reset() {
            // -- no-op, IISReset functionality has been removed
        }
        //
        //=======================================================================================
        /// <summary>
        /// recycle iis process
        /// </summary>
        public void recycle() {
            try {
                runIisUtil($"recycle --name \"{core.appConfig.name}\"");
                logger.Info($"{core.logCommonMessage},iis recycle, app [{core.appConfig.name}]");
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// set cookie in iis response
        /// </summary>
        /// <param name="name">The cookie key</param>
        /// <param name="value">The cookie value</param>
        /// <param name="dateExpires">If MinDate, no expiration and the cookie is not persistent. If not MinDate, the cookied expires on the is date and is persistent.</param>
        /// <param name="domain">The domain for this cookie. Typically the requestDomain.</param>
        /// <param name="path">the path for the cookie. typically "/"</param>
        /// <param name="secure">If true, this cookie will only be served over https.</param>
        public void addResponseCookie(string name, string value, DateTime dateExpires, string domain, string path, bool secure) {
            try {
                //
                LogController.log(core, "addResponseCookie enter, cookie name [" + name + "]", BaseClasses.CPLogBaseClass.LogLevel.Debug);
                //
                if ((httpContext == null) || (httpContext.Response == null) || (httpContext.Response.cookies == null)) {
                    if (httpContext == null) {
                        LogController.log(core, "addResponseCookie exit, httpContext null", BaseClasses.CPLogBaseClass.LogLevel.Debug);
                        return;
                    }
                    if (httpContext.Response == null) {
                        LogController.log(core, "addResponseCookie exit, httpContext.Response null", BaseClasses.CPLogBaseClass.LogLevel.Debug);
                        return;
                    }
                    if (httpContext.Response.cookies == null) {
                        LogController.log(core, "addResponseCookie exit, httpContext.Response.cookies null", BaseClasses.CPLogBaseClass.LogLevel.Debug);
                        return;
                    }
                    LogController.log(core, "addResponseCookie exit, httpContext.Response null hood but nothing null?", BaseClasses.CPLogBaseClass.LogLevel.Debug);
                    return;
                }
                //
                // -- page cache detector (row 12): a cookie other than the session cookies set during an armed render blocks storing
                if (core.doc.pageCacheArmed && !PageCacheController.getSessionCookieNames(core).Exists(n => n.Equals(name ?? "", StringComparison.OrdinalIgnoreCase))) {
                    core.doc.pageCacheBlock($"response cookie set [{name}]");
                }
                //
                // -- add cookie to httpContext response
                if (!httpContext.Response.cookies.ContainsKey(name)) {
                    httpContext.Response.cookies.Add(name, new HttpContextResponseCookie());
                }
                httpContext.Response.cookies[name].httpOnly = true;
                httpContext.Response.cookies[name].sameSite = HttpContextResponseCookieSameSiteMode.Lax;
                httpContext.Response.cookies[name].value = value;
                if (!isMinDate(dateExpires)) {
                    httpContext.Response.cookies[name].expires = dateExpires;
                }
                if (!string.IsNullOrEmpty(domain)) {
                    httpContext.Response.cookies[name].domain = domain;
                }
                if (!string.IsNullOrEmpty(path)) {
                    httpContext.Response.cookies[name].path = path;
                }
                httpContext.Response.cookies[name].secure = secure;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// set cookie in iis response. creates a cookie, to the current requestDomain, with "/" path, not secure.
        /// if requestDomain is a single-label host (e.g. "veronica", "localhost") or an IP address, omit the Domain attribute.
        ///   Browsers reject Set-Cookie with Domain set to a bare host or IP, so the cookie must be host-only.
        /// if requestDomain is domain.com, use .domain.com
        /// if requestDomain is www.domain.com, use .domain.com
        /// if requestDomain is www.test.domain.com, user .test.domain.com
        /// </summary>
        /// <param name="name">The cookie key</param>
        /// <param name="value">The cookie value</param>
        /// <param name="dateExpires">If MinDate, no expiration and the cookie is not persistent. If not MinDate, the cookied expires on the is date and is persistent.</param>
        public void addResponseCookie(string name, string value, DateTime dateExpires) {
            string cookieDomain = "";
            if (!string.IsNullOrEmpty(requestDomain)) {
                //
                // -- single-label hosts (e.g. "veronica", "localhost") and IP addresses must omit
                //    the Domain attribute - browsers silently reject Set-Cookie otherwise.
                //    An empty cookieDomain results in a host-only cookie scoped to the current origin.
                // -- convert www.domain.com to .domain.com
                // -- if a.b.domain.com, convert to .b.domain.com
                string[] domainSegments = requestDomain.Split('.');
                if (domainSegments.Length == 1) {
                    //
                    // -- single-label host, host-only cookie (no Domain attribute)
                    cookieDomain = "";
                } else if (System.Net.IPAddress.TryParse(requestDomain, out _)) {
                    //
                    // -- IP address host, host-only cookie (no Domain attribute)
                    cookieDomain = "";
                } else if (domainSegments.Length == 2) {
                    cookieDomain = $".{requestDomain}";
                } else {
                    for (var i = 1; i < domainSegments.Count(); i++) {
                        cookieDomain += $".{domainSegments[i]}";
                    }
                }
            }
            addResponseCookie(name, value, dateExpires, cookieDomain, "/", true);
        }
        //
        //====================================================================================================
        /// <summary>
        /// set cookie in iis response. creates a non-persistent cookie, to the current requestDomain, with "/" path, not secure
        /// </summary>
        /// <param name="name">The cookie key</param>
        /// <param name="value">The cookie value</param>
        public void addResponseCookie(string name, string value) {
            addResponseCookie(name, value, DateTime.MinValue);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Set iis response status
        /// </summary>
        /// <param name="status">A string starting with the response number (like 200 or 404) followed by the response message</param>
        public void setResponseStatus(string status) {
            if (!core.doc.continueProcessing) { return; }
            if ((httpContext == null) || (httpContext.Response == null)) { return; }
            //
            httpContext.Response.status = status;
        }
        //
        //====================================================================================================
        /// <summary>
        /// return response cookie name=value in a querystring format
        /// </summary>
        public string responseCookies {
            get {
                string result = "";
                string delimiter = "";
                foreach (KeyValuePair<string, HttpContextResponseCookie> kvp in httpContext.Response.cookies) {
                    result += delimiter + kvp.Key + "=" + kvp.Value.value;
                    delimiter = "&";
                }
                return result;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// return response headers name=value in a querystring format
        /// </summary>
        public string responseHeaders {
            get {
                string result = "";
                string delimiter = "";
                foreach (HttpContextResponseHeader header in httpContext.Response.headers) {
                    result += delimiter + header.name + "=" + header.value;
                    delimiter = "&";
                }
                return result;
            }
        }
        //
        //===========================================================================================
        /// <summary>
        /// 
        /// </summary>
        public string responseContentType {
            get {
                if ((httpContext == null) || (httpContext.Response == null)) { return ""; }
                return httpContext.Response.contentType;
            }
            set {
                if ((httpContext == null) || (httpContext.Response == null)) { return; }
                httpContext.Response.contentType = value;
            }
        }
        //
        //===========================================================================================
        /// <summary>
        /// 
        /// </summary>
        /// <param name="HeaderName"></param>
        /// <param name="HeaderValue"></param>
        public void addResponseHeader(string HeaderName, string HeaderValue) {
            try {
                if (!core.doc.continueProcessing) { return; }
                if ((httpContext == null) || (httpContext.Response == null)) { return; }
                //
                httpContext.Response.headers.Add(new HttpContextResponseHeader() {
                    name = HeaderName,
                    value = HeaderValue
                });
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //===========================================================================================
        /// <summary>
        /// redirect, and return a message explain redirection to admins
        /// if redirection cannot happen, return empty string as flag to not abort page
        /// </summary>
        /// <param name="srcUrl_nonEncoded"></param>
        /// <param name="redirectReason"></param>
        /// <param name="isPageNotFound"></param>
        /// <param name="allowDebugMessage">If true, when visit property debugging is enabled, the routine returns </param>
        public string redirect(string srcUrl_nonEncoded, string redirectReason, bool isPageNotFound, bool allowDebugMessage, bool isPermanentRedirect) {
            string result = HtmlController.div($"Redirecting to [{srcUrl_nonEncoded}], reason [{redirectReason}]", "ccWarningBox");
            //
            // -- page cache: any redirect call, including the guard paths below that only return the message, blocks storing this render.
            // -- the other redirect overloads all call this one.
            core.doc.pageCacheRedirectCalled = true;
            try {
                if (httpContext?.Response == null) return result;

                // -- Convert link to a long link on this domain if not already absolute
                string absoluteUrl, rootRelativeUrl;
                srcUrl_nonEncoded = normalizeUrl(srcUrl_nonEncoded, out absoluteUrl, out rootRelativeUrl);

                if (string.IsNullOrEmpty(srcUrl_nonEncoded)) {
                    logger.Error(new GenericException($"Redirect was called with a blank Link. Redirect Reason [{redirectReason}]"), $"{core.logCommonMessage}");
                    return result;
                }

                // Prevent cyclic redirects
                if (requestForm.Count == 0 && requestUrlSource == absoluteUrl) {
                    logger.Error(new GenericException(
                        $"Redirect was called to the same URL, requestUrl is [{requestUrl}], requestUrlSource is [{requestUrlSource}]. " +
                        $"This redirect is only allowed if either the form or querystring has changed to prevent cyclic redirects. Redirect Reason [{redirectReason}]"), $"{core.logCommonMessage}");
                    return result;
                }

                LogController.setSiteWarning(core, "Page Not Found Redirect", $"Page Not Found Redirect [{requestUrlSource}]", isPageNotFound);

                if (isPageNotFound) {
                    // -- Do a PageNotFound then redirect
                    if (!string.IsNullOrEmpty(rootRelativeUrl)) {
                        core.db.executeNonQuery("Update ccContentWatch set link=null where link=@link", new Dictionary<string, object> { { "@link", rootRelativeUrl } });
                    }

                    if (allowDebugMessage && core.doc.visitPropertyAllowDebugging) {
                        string encodedLink = srcUrl_nonEncoded;
                        result = $"<div style=\"padding:20px;border:1px dashed black;background-color:white;color:black;\">{redirectReason}<p>Page Not Found. Click to continue the redirect to <a href={encodedLink}>{HtmlController.encodeHtml(srcUrl_nonEncoded)}</a>...</p></div>";
                        core.doc.continueProcessing = false;
                        return result;
                    }

                    setResponseStatus(WebServerController.httpResponseStatus.NotFound);
                    core.doc.continueProcessing = false;
                    return result;
                }

                logger.Info($"{core.logCommonMessage},Redirect called, from [{requestUrl}], to [{srcUrl_nonEncoded}], reason [{redirectReason}]");

                if (allowDebugMessage && core.doc.visitPropertyAllowDebugging) {
                    string encodedLink = srcUrl_nonEncoded;
                    result = $"<div style=\"padding:20px;border:1px dashed black;background-color:white;color:black;\">{redirectReason}<p>Click to continue the redirect to <a href={encodedLink}>{HtmlController.encodeHtml(srcUrl_nonEncoded)}</a>...</p></div>";
                    core.doc.continueProcessing = false;
                    return result;
                }

                // -- Redirect now
                clearResponseBuffer();
                setResponseStatus(isPermanentRedirect
                    ? WebServerController.httpResponseStatus.MovedPermanently
                    : WebServerController.httpResponseStatus.MovedTemporarily_Found);
                httpContext.Response.redirectUrl = srcUrl_nonEncoded;
                httpContext.ApplicationInstance.CompleteRequest();
                core.doc.continueProcessing = false;
                return result;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// normalize a url and return the root relative and absolute versions
        /// </summary>
        /// <param name="srcUrl_nonEncoded"></param>
        /// <param name="absoluteUrl"></param>
        /// <param name="rootRelativeUrl"></param>
        /// <returns></returns>
        public string normalizeUrl(string srcUrl_nonEncoded, out string absoluteUrl, out string rootRelativeUrl) {
            absoluteUrl = srcUrl_nonEncoded ?? "";
            rootRelativeUrl = "";
            if (string.IsNullOrEmpty(srcUrl_nonEncoded)) { return srcUrl_nonEncoded ?? ""; }
            //
            // -- pass through absolute URIs with non-http(s) schemes (e.g. claude://, custom://)
            // -- these are valid redirect targets (OAuth custom-scheme callbacks) and must not
            // -- be treated as relative paths on this site
            if (srcUrl_nonEncoded.Contains("://")
                && Uri.TryCreate(srcUrl_nonEncoded, UriKind.Absolute, out var parsedUri)
                && !parsedUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                && !parsedUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) {
                return srcUrl_nonEncoded;
            }
            if (!srcUrl_nonEncoded.left(4).ToLowerInvariant().Equals("http")) {
                if (srcUrl_nonEncoded.left(1) == "/") {
                    // Root relative, do nothing
                } else if (srcUrl_nonEncoded.left(1) == "?") {
                    srcUrl_nonEncoded = requestPathPage + srcUrl_nonEncoded;
                } else {
                    srcUrl_nonEncoded = requestPath + srcUrl_nonEncoded;
                }
                rootRelativeUrl = srcUrl_nonEncoded;
                rootRelativeUrl = GenericController.convertLinkToShortLink(rootRelativeUrl, requestDomain, core.appConfig.cdnFileUrl);
                rootRelativeUrl = GenericController.encodeVirtualPath(rootRelativeUrl, core.appConfig.cdnFileUrl, appRootPath, requestDomain);
                absoluteUrl = requestProtocol + requestDomain + rootRelativeUrl;
            }

            return srcUrl_nonEncoded;
        }
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        /// <param name="NonEncodedLink"></param>
        /// <param name="RedirectReason"></param>
        /// <returns></returns>
        public string redirect(string NonEncodedLink, string RedirectReason)
            => redirect(NonEncodedLink, RedirectReason, false);
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        /// <param name="NonEncodedLink"></param>
        /// <param name="RedirectReason"></param>
        /// <param name="IsPageNotFound"></param>
        /// <returns></returns>
        public string redirect(string NonEncodedLink, string RedirectReason, bool IsPageNotFound)
            => redirect(NonEncodedLink, RedirectReason, IsPageNotFound, true, true);
        //========================================================================
        /// <summary>
        /// 
        /// </summary>
        /// <param name="contentName"></param>
        /// <param name="recordId"></param>
        /// <param name="fieldName"></param>
        /// <returns></returns>
        public bool redirectByRecord_ReturnStatus(string contentName, int recordId, string fieldName) {
            try {
                string iContentName = GenericController.getText(contentName);
                int iRecordId = GenericController.getInteger(recordId);
                string iFieldName = GenericController.getText(fieldName, "link");
                bool result = false;
                using (var csData = new CsModel(core)) {
                    if (csData.open(iContentName, "ID=" + iRecordId)) {
                        //
                        // Assume all Link fields are already encoded -- as this is how they would appear if the admin cut and pasted
                        string EncodedLink = getText(csData.getText(iFieldName)).Trim(' ');
                        bool BlockRedirect = false;
                        string LinkPrefix = "";
                        string NonEncodedLink = "";
                        if (string.IsNullOrEmpty(EncodedLink)) {
                            BlockRedirect = true;
                        } else {
                            //
                            // ----- handle content special cases (prevent redirect to deleted records)
                            //
                            NonEncodedLink = GenericController.decodeResponseVariable(EncodedLink);
                            if (iContentName.ToLowerInvariant() == "content watch") {
                                //
                                // ----- special case
                                //       if this is a content watch record, check the underlying content for
                                //       inactive or expired before redirecting
                                //
                                LinkPrefix = core.webServer.requestContentWatchPrefix;
                                int contentId = csData.getInteger("ContentID");
                                var contentMeta = ContentMetadataModel.create(core, contentId);
                                contentMeta.name = MetadataController.getContentNameByID(core, contentId);
                                int HostRecordId = 0;
                                if (string.IsNullOrEmpty(contentMeta.name)) {
                                    //
                                    // ----- Content Watch with a bad ContentID, mark inactive
                                    //
                                    BlockRedirect = true;
                                    csData.set("active", 0);
                                } else {
                                    HostRecordId = (csData.getInteger("RecordID"));
                                    if (HostRecordId == 0) {
                                        //
                                        // ----- Content Watch with a bad iRecordID, mark inactive
                                        //
                                        BlockRedirect = true;
                                        csData.set("active", 0);
                                    } else {
                                        using var CSHost = new CsModel(core);
                                        CSHost.open(contentMeta.name, "ID=" + HostRecordId);
                                        if (!CSHost.ok()) {
                                            //
                                            // ----- Content Watch host record not found, mark inactive
                                            //
                                            BlockRedirect = true;
                                            csData.set("active", 0);
                                        }
                                    }
                                }
                                if (BlockRedirect) {
                                    //
                                    // ----- if a content watch record is blocked, delete the content tracking
                                    //
                                    MetadataController.deleteContentRules(core, contentMeta, HostRecordId);
                                }
                            }
                        }
                        if (!BlockRedirect) {
                            //
                            // If link incorrectly includes the LinkPrefix, take it off first, then add it back
                            //
                            NonEncodedLink = GenericController.removeUrlPrefix(NonEncodedLink, LinkPrefix);
                            if (csData.isFieldSupported("Clicks")) {
                                csData.set("Clicks", (csData.getNumber("Clicks")) + 1);
                            }
                            core.webServer.redirect(LinkPrefix + NonEncodedLink, "Redirect by Record, content [" + contentName + "], recordId [" + recordId + "], field [" + fieldName + "], called from " + GenericController.getCallStack(), false, false, false);
                            result = true;
                        }
                    }
                }
                return result;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //========================================================================
        /// <summary>
        /// 
        /// </summary>
        /// <returns></returns>
        public string getBrowserAcceptLanguage() {
            try {
                string AcceptLanguageString = (httpContext.Request.ServerVariables.ContainsKey("HTTP_ACCEPT_LANGUAGE")) ? httpContext.Request.ServerVariables["HTTP_ACCEPT_LANGUAGE"] : "";
                int CommaPosition = GenericController.strInstr(1, AcceptLanguageString, ",");
                while (CommaPosition != 0) {
                    string AcceptLanguage = (AcceptLanguageString.left(CommaPosition - 1)).Trim(' ');
                    AcceptLanguageString = AcceptLanguageString.Substring(CommaPosition);
                    if (AcceptLanguage.Length > 0) {
                        int DashPosition = GenericController.strInstr(1, AcceptLanguage, "-");
                        if (DashPosition > 1) {
                            AcceptLanguage = AcceptLanguage.left(DashPosition - 1);
                        }
                        DashPosition = GenericController.strInstr(1, AcceptLanguage, ";");
                        if (DashPosition > 1) {
                            return AcceptLanguage.left(DashPosition - 1);
                        }
                    }
                    CommaPosition = GenericController.strInstr(1, AcceptLanguageString, ",");
                }
                return "";
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public void flushStream() {
            if ((httpContext == null) || (httpContext.Response == null)) { return; }
            httpContext.Response.Flush();
        }
        //
        //====================================================================================================
        /// <summary>
        /// Verify a site exists, it not add it, it is does, verify all its settings
        /// </summary>
        /// <param name="appName"></param>
        /// <param name="DomainName"></param>
        /// <param name="wwwRootPath"></param>
        /// <param name="isFramework">When true, configure the app pool for .NET Framework 4.x (ManagedRuntimeVersion v4.0). When false, configure for .NET Core (no managed code).</param>
        public void verifySite(string appName, string DomainName, string wwwRootPath, bool isFramework = false) {
            try {
                string frameworkFlag = isFramework ? " --framework" : "";
                string safePath = wwwRootPath.TrimEnd('\\');
                runIisUtil($"verify-site --name \"{appName}\" --domain \"{DomainName}\" --path \"{safePath}\"{frameworkFlag}");
            } catch (Exception ex) {
                logger.Error($"{core.logCommonMessage}", ex, "verifySite");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// verify the application pool. If it exists, update it. If not, create it
        /// </summary>
        /// <param name="poolName"></param>
        /// <param name="isFramework">When true, configure for .NET Framework 4.x. When false, configure for .NET Core (no managed code).</param>
        public void verifyAppPool(string poolName, bool isFramework = false) {
            try {
                string frameworkFlag = isFramework ? " --framework" : "";
                runIisUtil($"verify-apppool --name \"{poolName}\"{frameworkFlag}");
            } catch (Exception ex) {
                logger.Error($"{core.logCommonMessage}", ex, "verifyAppPool");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Stop the application pool by name. Waits for the pool to fully stop before returning.
        /// </summary>
        /// <param name="poolName"></param>
        public void stopAppPool(string poolName) {
            try {
                runIisUtil($"stop-apppool --name \"{poolName}\"");
            } catch (Exception ex) {
                logger.Error($"{core.logCommonMessage}", ex, "stopAppPool");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Delete the application pool by name.
        /// </summary>
        /// <param name="poolName"></param>
        public void deleteAppPool(string poolName) {
            try {
                runIisUtil($"delete-apppool --name \"{poolName}\"");
            } catch (Exception ex) {
                logger.Error($"{core.logCommonMessage}", ex, "deleteAppPool");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// remove a site by its name
        /// </summary>
        /// <param name="appName"></param>
        public void deleteWebsite(string appName) {
            try {
                runIisUtil($"delete-site --name \"{appName}\"");
            } catch (Exception ex) {
                logger.Error($"{core.logCommonMessage}", ex, "deleteWebsite");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// verify the website. If it exists, update it. If not, create it
        /// </summary>
        /// <param name="appName"></param>
        /// <param name="domainName"></param>
        /// <param name="wwwRootPath"></param>
        /// <param name="appPool"></param>
        public void verifyWebsite(string appName, string domainName, string wwwRootPath, string appPool) {
            try {
                string safePath = wwwRootPath.TrimEnd('\\');
                runIisUtil($"verify-site --name \"{appName}\" --domain \"{domainName}\" --path \"{safePath}\"");
            } catch (Exception ex) {
                logger.Error($"{core.logCommonMessage}", ex, "verifyWebsite");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// return true if the binding exists
        /// </summary>
        /// <param name="cp"></param>
        /// <param name="appName"></param>
        /// <param name="domainName"></param>
        /// <param name="returnUserMessage">If the binding does not exist, this will contain a user-friendly message.</param>
        public static bool isValidBinding(CPBaseClass cp, string appName, string domainName, ref string returnUserMessage) {
            try {
                if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) { return true; }
                string iisUtilPath = getIisUtilPath();
                using var process = new System.Diagnostics.Process();
                process.StartInfo.FileName = iisUtilPath;
                process.StartInfo.Arguments = $"is-valid-binding --name \"{appName}\" --domain \"{domainName}\"";
                process.StartInfo.UseShellExecute = false;
                process.StartInfo.RedirectStandardOutput = true;
                process.StartInfo.RedirectStandardError = true;
                process.StartInfo.CreateNoWindow = true;
                process.Start();
                string output = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit(60000);
                if (process.ExitCode == 0) {
                    return true;
                }
                if (process.ExitCode == 3) {
                    // not valid — output contains the user message
                    returnUserMessage = output;
                    return false;
                }
                // unexpected error
                returnUserMessage = output;
                return false;
            } catch (Exception ex) {
                logger.Warn($"isValidBinding skipped, iisutil not available: {ex.Message}");
                return true;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// verify a binding exists for the 
        /// </summary>
        /// <param name="appName"></param>
        /// <param name="domainName"></param>
        public void verifyWebsiteBinding(string appName, string domainName) {
            try {
                runIisUtil($"verify-binding --name \"{appName}\" --domain \"{domainName}\"");
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Keep a site loaded so visitors do not wait for a cold start. The app pool always runs with no idle timeout,
        /// and IIS requests the home page when the application starts and after each recycle.
        /// Call after the site is built, because it starts the site.
        /// Not part of verifySite, so existing sites are not changed.
        /// Throws if the IIS Application Initialization feature is not installed.
        /// </summary>
        /// <param name="appName"></param>
        /// <param name="domainName">The domain used for the home page request. It must have a binding on the site.</param>
        public void verifyPreload(string appName, string domainName) {
            try {
                runIisUtil($"verify-preload --name \"{appName}\" --domain \"{domainName}\"");
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage},verifyPreload");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Return true if the IIS Application Initialization feature (Web-AppInit) is installed. verifyPreload requires it.
        /// Throws if IIS is not installed.
        /// </summary>
        public bool isPreloadInstalled() {
            var (exitCode, _, stderr) = startIisUtil("is-preload-installed");
            if (exitCode == 0) { return true; }
            if (exitCode == 3) { return false; }
            throw new GenericException($"iisutil exited with code {exitCode}: {stderr}");
        }
        //
        //====================================================================================================
        /// <summary>
        /// Compare this application's IIS site to the expected configuration in patterns/iis-configuration.md.
        /// Read only. Requires admin privileges, so it cannot run in the website process.
        /// </summary>
        /// <param name="errors">problems that stop the site, or are likely to</param>
        /// <param name="warnings">settings that are not as expected</param>
        public void auditSite(out List<string> errors, out List<string> warnings) {
            const string errorPrefix = "error|";
            const string warningPrefix = "warning|";
            errors = new List<string>();
            warnings = new List<string>();
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) { return; }
            string appPath = core.appConfig.effectiveAppPath;
            // -- detect framework vs core the same way the build does
            string arguments = $"audit-site --name \"{core.appConfig.name}\" --path \"{appPath.TrimEnd('\\')}\"";
            if (System.IO.File.Exists(System.IO.Path.Combine(appPath, "default.aspx"))) { arguments += " --framework"; }
            string filesUrl = core.appConfig.cdnFileUrl;
            if (!string.IsNullOrEmpty(filesUrl) && filesUrl.IndexOf("://", StringComparison.InvariantCulture) < 0) {
                arguments += $" --files-url \"{filesUrl}\" --files-path \"{core.appConfig.localFilesPath.TrimEnd('\\')}\"";
            }
            var (exitCode, stdout, stderr) = startIisUtil(arguments);
            if (exitCode != 0) { throw new GenericException($"iisutil exited with code {exitCode}: {stderr}"); }
            foreach (string line in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
                if (line.StartsWith(errorPrefix, StringComparison.Ordinal)) { errors.Add(line.Substring(errorPrefix.Length)); }
                if (line.StartsWith(warningPrefix, StringComparison.Ordinal)) { warnings.Add(line.Substring(warningPrefix.Length)); }
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Return the Windows account the site runs as, like IIS AppPool\appName. Requires admin privileges.
        /// </summary>
        public string getAppPoolAccount(string appName) {
            var (exitCode, stdout, stderr) = startIisUtil($"apppool-account --name \"{appName}\"");
            if (exitCode != 0) { throw new GenericException($"iisutil exited with code {exitCode}: {stderr}"); }
            return stdout;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Return the folders used by every IIS site on this server, and the Windows account that uses each. Requires admin privileges.
        /// </summary>
        public List<(string siteName, string account, string path)> getIisFolders() {
            var (exitCode, stdout, stderr) = startIisUtil("list-folders");
            if (exitCode != 0) { throw new GenericException($"iisutil exited with code {exitCode}: {stderr}"); }
            var result = new List<(string siteName, string account, string path)>();
            foreach (string line in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
                string[] parts = line.Split('|');
                if (parts.Length == 3) { result.Add((parts[0], parts[1], parts[2])); }
            }
            return result;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Install the IIS Application Initialization feature (Web-AppInit). Requires admin privileges.
        /// IIS may restart its worker processes. Returns a message for the user.
        /// </summary>
        public string installPreload() {
            var (exitCode, stdout, stderr) = startIisUtil("install-preload");
            if (exitCode != 0) { throw new GenericException($"iisutil exited with code {exitCode}: {stderr}"); }
            return stdout;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Verify the CDN virtual directory exists in IIS for this application.
        /// Safe to call during upgrade — only adds the virtual directory if missing, does not modify bindings or app pool.
        /// </summary>
        public void verifyCdnVirtualDirectory() {
            try {
                string cdnFilesPrefix = core.appConfig.cdnFileUrl;
                if (string.IsNullOrEmpty(cdnFilesPrefix)) { return; }
                if (cdnFilesPrefix.IndexOf("://", StringComparison.InvariantCulture) >= 0) { return; }
                string safePath = core.appConfig.localFilesPath.TrimEnd('\\');
                runIisUtil($"verify-cdn-vdir --name \"{core.appConfig.name}\" --cdn-prefix \"{cdnFilesPrefix}\" --physical-path \"{safePath}\"");
            } catch (Exception ex) {
                logger.Warn($"{core.logCommonMessage},verifyCdnVirtualDirectory failed, IIS site may not exist or is misconfigured. Upgrade will continue. Error: {ex.Message}");
            }
        }
        //
        //========================================================================
        /// <summary>
        /// 
        /// </summary>
        public void clearResponseBuffer() {
            httpContext.Response.headers.Clear();
        }
        //
        //====================================================================================================
        /// <summary>
        /// Sync a list of blocked IP addresses to the IIS ipSecurity deny list for the specified site.
        /// Replaces the site's existing entries with the provided list. Nothing is saved to IIS if the list is unchanged.
        /// Requires admin privileges — must run from the TaskService process, not the app pool worker.
        /// Throws if the sync fails, so the caller can try again. Does nothing if not running on Windows.
        /// </summary>
        /// <param name="core">The core controller instance.</param>
        /// <param name="siteName">The IIS site name to apply the IP blocks to.</param>
        /// <param name="blockedIpAddresses">List of IP addresses to deny. All existing deny entries are replaced.</param>
        public static void syncIpBlocksToIIS(CoreController core, string siteName, List<string> blockedIpAddresses) {
            try {
                if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) {
                    logger.Info($"{core.logCommonMessage},syncIpBlocksToIIS skipped, not running on Windows");
                    return;
                }
                string ipArgs = string.Join(" ", blockedIpAddresses
                    .Where(ip => !string.IsNullOrWhiteSpace(ip))
                    // pass the parsed address, the text can have more in it
                    .Select(ip => IPAddress.TryParse(ip.Trim(), out IPAddress address) ? address.ToString() : "")
                    .Where(ip => ip.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(ip => $"--ip \"{ip}\""));
                string arguments = $"sync-ip-blocks --name \"{siteName}\" {ipArgs}";
                string iisUtilPath = getIisUtilPath();
                using var process = new System.Diagnostics.Process();
                process.StartInfo.FileName = iisUtilPath;
                process.StartInfo.Arguments = arguments;
                process.StartInfo.UseShellExecute = false;
                process.StartInfo.CreateNoWindow = true;
                process.StartInfo.RedirectStandardError = true;
                process.Start();
                // read in the background, because ReadToEnd would wait past the timeout
                var stderrTask = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(60000)) {
                    // iisutil is not stopped, it may be saving. The next sync compares the list again
                    throw new GenericException("syncIpBlocksToIIS failed, iisutil did not finish within 60 seconds");
                }
                string stderr = stderrTask.Result;
                if (process.ExitCode != 0) {
                    logger.Warn($"{core.logCommonMessage},syncIpBlocksToIIS failed, exit code [{process.ExitCode}], stderr [{stderr}]");
                    throw new GenericException($"syncIpBlocksToIIS failed, exit code [{process.ExitCode}], stderr [{stderr}]");
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Resolve the path to iisutil.exe, which lives alongside the executing assembly.
        /// </summary>
        private static string getIisUtilPath() {
            string assemblyDir = System.IO.Path.GetDirectoryName(typeof(WebServerController).Assembly.Location);
            string iisUtilPath = System.IO.Path.Combine(assemblyDir, "iisutil.exe");
            if (!System.IO.File.Exists(iisUtilPath)) {
                throw new System.IO.FileNotFoundException($"iisutil.exe not found at [{iisUtilPath}]. IIS management requires iisutil.exe in the same directory as Processor.dll.");
            }
            return iisUtilPath;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Run iisutil.exe with the given arguments. Throws on non-zero exit code.
        /// </summary>
        private void runIisUtil(string arguments) {
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) {
                logger.Info($"{core.logCommonMessage},runIisUtil skipped, not running on Windows");
                return;
            }
            var (exitCode, stdout, stderr) = startIisUtil(arguments);
            if (exitCode != 0) {
                throw new GenericException($"iisutil exited with code {exitCode}: {stderr}");
            }
            if (!string.IsNullOrEmpty(stdout)) {
                logger.Info($"{core.logCommonMessage},iisutil output: {stdout}");
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Run iisutil.exe with the given arguments. Windows only. Returns the exit code and output.
        /// </summary>
        private (int exitCode, string stdout, string stderr) startIisUtil(string arguments) {
            string iisUtilPath = getIisUtilPath();
            logger.Info($"{core.logCommonMessage},runIisUtil, args=[{arguments}]");
            using var process = new System.Diagnostics.Process();
            process.StartInfo.FileName = iisUtilPath;
            process.StartInfo.Arguments = arguments;
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.CreateNoWindow = true;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.RedirectStandardError = true;
            process.Start();
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit(300000);
            return (process.ExitCode, stdout.Trim(), stderr.Trim());
        }
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }
    //
    // ====================================================================================================
    /// <summary>
    /// QueryString, Form and cookie Processing variables
    /// </summary>
    public class CookieClass {
        /// <summary>
        /// 
        /// </summary>
        public string name { get; set; }
        /// <summary>
        /// 
        /// </summary>
        public string value { get; set; }
    }
}