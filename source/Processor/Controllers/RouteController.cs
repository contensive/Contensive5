
using Contensive.BaseClasses;
using Contensive.Exceptions;
using Contensive.Models.Db;
using Contensive.Processor.Models.Domain;
using System;
using System.Collections.Generic;
using System.Linq;
using static Contensive.Processor.Constants;
using static Contensive.Processor.Controllers.GenericController;

namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// static class controller
    /// </summary>
    public static class RouteController {
        //
        //====================================================================================================
        /// <summary>
        /// Convert a route to the anticipated format (lowercase,no leading /, no trailing /)
        /// </summary>
        /// <param name="route"></param>
        /// <returns></returns>
        public static string normalizeRoute(string route) {
            try {
                if (string.IsNullOrWhiteSpace(route)) {
                    return string.Empty;
                }
                string normalizedRoute = route.ToLowerInvariant().Trim();
                if (string.IsNullOrEmpty(normalizedRoute)) {
                    return string.Empty;
                }
                normalizedRoute = FileController.convertToUnixSlash(normalizedRoute);
                while (normalizedRoute.IndexOf("//", StringComparison.InvariantCultureIgnoreCase) >= 0) {
                    normalizedRoute = normalizedRoute.Replace("//", "/");
                }
                if (route.Equals("/")) {
                    return string.Empty;
                }
                if (normalizedRoute.left(1).Equals("/")) {
                    normalizedRoute = normalizedRoute.Substring(1);
                }
                if (normalizedRoute.Substring(normalizedRoute.Length - 1, 1).Equals("/")) {
                    normalizedRoute = normalizedRoute.left(normalizedRoute.Length - 1);
                }
                return normalizedRoute;
            } catch (Exception ex) {
                throw new GenericException("Unexpected exception in normalizeRoute(route=[" + route + "])", ex);
            }
        }
        //
        //=============================================================================
        /// <summary>
        /// Add a canonical tag to the page head.
        /// Contensive canonical standard: lowercase, no trailing slash.
        /// Landing page special case: if the page is the domain landing page
        /// with no query string, canonical is the domain root (https://domain.com)
        /// </summary>
        /// <param name="core"></param>
        /// <param name="pageId">The page being rendered</param>
        /// <param name="queryStringSuffix">Query string from the link alias record or URL (empty string if none)</param>
        /// <param name="overrideCanonicalPath">Optional: the canonical path to use (e.g., from a replacement URL). If null, looks up the page's primary link alias.</param>
        private static void addCanonicalTag(CoreController core, int pageId, string queryStringSuffix, string overrideCanonicalPath = null) {
            //
            // -- skip if pageId is not valid
            if (pageId <= 0) { return; }
            //
            // -- skip if a canonical tag has already been added
            if (core.doc.htmlMetaContent_OtherTags.Any(t => t.content.Contains("rel=\"canonical\""))) { return; }
            //
            // -- landing page special case
            bool hasQueryString = !string.IsNullOrEmpty(queryStringSuffix)
                || !string.IsNullOrEmpty(core.cpParent.Request.QueryString);
            if (pageId == core.domain.rootPageId && pageId != 0 && !hasQueryString) {
                //
                // -- landing page with no query string, canonical is domain root (no trailing slash)
                string domainRoot = $"{core.webServer.requestProtocol}{core.webServer.requestDomain}";
                core.html.addHeadTag($"<link rel=\"canonical\" href=\"{domainRoot}\">", "canonical tag");
                return;
            }
            //
            // -- normal page: use override path if provided, otherwise look up primary link alias
            string canonicalPath;
            if (!string.IsNullOrEmpty(overrideCanonicalPath)) {
                canonicalPath = overrideCanonicalPath;
                //
                // -- defensive check: if override path is "/" and this is a landing page, ensure we use domain root
                // -- (this should already be handled by the landing page check above, but provides extra safety)
                if (canonicalPath.Equals("/") && pageId == core.domain.rootPageId && pageId != 0) {
                    string domainRoot = $"{core.webServer.requestProtocol}{core.webServer.requestDomain}";
                    core.html.addHeadTag($"<link rel=\"canonical\" href=\"{domainRoot}\">", "canonical tag");
                    return;
                }
            } else {
                canonicalPath = LinkAliasController.getLinkAlias(core, pageId, queryStringSuffix, "");
            }
            if (string.IsNullOrEmpty(canonicalPath)) { return; }
            //
            // -- build absolute canonical URL (lowercase, no trailing slash)
            string absoluteCanonicalUrl, relativeCanonicalUrl;
            canonicalPath = $"/{normalizeRoute(canonicalPath)}";
            core.webServer.normalizeUrl(canonicalPath, out absoluteCanonicalUrl, out relativeCanonicalUrl);
            core.html.addHeadTag($"<link rel=\"canonical\" href=\"{absoluteCanonicalUrl}\">", "canonical tag");
        }
        //
        //=============================================================================
        /// <summary>
        /// Executes the current route. To determine the route:
        /// route can be from URL, or from routeOverride
        /// how to process route
        /// -- urlParameters - /urlParameter(0)/urlParameter(1)/etc.
        /// -- first try full url, then remove them from the left and test until last, try just urlParameter(0)
        /// ---- so url /a/b/c, with addon /a and addon /a/b -> would run addon /a/b
        /// 
        /// </summary>
        /// <returns>The doc created by the default addon. (html, json, etc)</returns>
        public static string executeRoute(CoreController core, string routeOverride) {
            try {
                //
                // -- check appConfig
                if (core?.appConfig?.enabled == null || !core.appConfig.enabled) {
                    if (core == null) { throw new GenericException("executeRoute failed because coreController null"); }
                    if (core?.appConfig == null) { throw new GenericException("executeRoute failed because core.appConfig null"); }
                    logger.Debug($"{core.logCommonMessage},executeRoute returned empty because application [" + core.appConfig.name + "] is marked inactive in config.json");
                    return string.Empty;
                }
                string routeRequest = core.docProperties.getText(RequestNameRemoteMethodAddon);
                string requestPathPage = core.webServer.requestPathPage;
                LogController.log(core, $"CoreController executeRoute, enter, routeOverride [{routeOverride}], routeRequest [{routeRequest}], requestPathPage [{requestPathPage}]", BaseClasses.CPLogBaseClass.LogLevel.Trace);
                //
                // -- debug defaults on, so if not on, set it off and clear what was collected
                core.doc.visitPropertyAllowDebugging = core.visitProperty.getBoolean("AllowDebugging");
                if (!core.doc.visitPropertyAllowDebugging) { core.doc.testPointMessage = ""; }
                //
                // -- test fix for 404 response during routing - could it be a response left over from processing before we are called
                core.webServer.setResponseStatus(WebServerController.httpResponseStatus.OK);
                //
                // -- execute intercept methods first, like login, that run before the route that returns the page
                // -- intercept routes should be addons alos
                //
                // -- determine the route: try routeOverride
                string requestedRoute = normalizeRoute(routeOverride);
                if (string.IsNullOrEmpty(requestedRoute)) {
                    //
                    // -- no override, try argument route (remoteMethodAddon=)
                    requestedRoute = normalizeRoute(routeRequest);
                    if (string.IsNullOrEmpty(requestedRoute)) {
                        //
                        // -- no override or argument, use the url as the route
                        requestedRoute = normalizeRoute(requestPathPage);
                    }
                }
                //
                // -- staging gate: block unauthenticated access when passphrase is set
                {
                    string stagingGateResult = StagingGateController.processGate(core, requestedRoute);
                    if (!string.IsNullOrEmpty(stagingGateResult)) {
                        return stagingGateResult;
                    }
                }
                //
                // -- anonymous page cache lookup (mode on: serve a hit, or strip header doc properties and arm the detectors; observe: arm only; off: nothing)
                if (PageCacheController.tryLookup(core, routeOverride, routeRequest, requestedRoute, out string pageCacheResponse)) {
                    return pageCacheResponse;
                }
                //
                // -- legacy email intercept methods
                // todo -- convert email intercept methods to remote methods
                if (core.docProperties.getInteger(rnEmailOpenFlag) > 0) {
                    //
                    // -- Process Email Open
                    return (new Contensive.Processor.Addons.Primitives.OpenEmailClass()).Execute(core.cpParent).ToString();
                }
                if (core.docProperties.getInteger(rnEmailClickFlag) > 0) {
                    //
                    // -- Process Email click, execute and continue
                    (new Contensive.Processor.Addons.Primitives.ClickEmailClass()).Execute(core.cpParent).ToString();
                }
                if (!string.IsNullOrWhiteSpace(core.docProperties.getText(rnEmailBlockRecipientEmail))) {
                    //
                    // -- Process Email block
                    return (new Contensive.Processor.Addons.Primitives.BlockEmailClass()).Execute(core.cpParent).ToString();
                }
                //
                // -- legacy form process methods
                // -- returned userError is a problem. 
                string userErrorMessage = "";
                processBuiltInForms(core, userErrorMessage);
                if (!string.IsNullOrEmpty(userErrorMessage)) { core.cpParent.UserError.Add(userErrorMessage); }
                //
                // -- try legacy methods (?method=login)
                string methodRouteResult = "";
                if (tryExecuteMethodRoute(core, requestedRoute, ref methodRouteResult)) {
                    return methodRouteResult;
                }
                //
                // -- try route Dictionary (addons, admin, link forwards, link alias), from full route to first segment one at a time
                // -- addons and admin are addon execution, link forward and link alias are page manager execution
                string routeDictionaryResult = "";
                if (tryExecuteRouteDictionary(core, requestedRoute, requestPathPage, ref routeDictionaryResult)) {
                    return routeDictionaryResult;
                }
                //
                // -- add canonical tag for pages not matched by a link alias
                {
                    int pageId = core.docProperties.getInteger("bid");
                    if (pageId == 0) {
                        // -- no bid means page manager will use the landing page
                        pageId = core.domain.rootPageId;
                    }
                    string urlQueryString = core.cpParent.Request.QueryString;
                    if (pageId > 0) {
                        addCanonicalTag(core, pageId, urlQueryString);
                    }
                }
                //
                // -- default route, try domain default route first, then site default route, then just use page manager
                AddonModel routeAddon = null;
                if (core.domain.defaultRouteId > 0) {
                    routeAddon = core.cacheRuntime.addonCache.create(core.domain.defaultRouteId);
                }
                if (routeAddon == null && core.siteProperties.defaultRouteId > 0) {
                    routeAddon = core.cacheRuntime.addonCache.create(core.siteProperties.defaultRouteId);
                }
                if (routeAddon == null) {
                    routeAddon = core.cacheRuntime.addonCache.create(addonGuidPageManager);
                }
                if (routeAddon != null) {
                    //
                    // -- default route is run if no other route is found, which includes the route=defaultPage (default.aspx)
                    CPUtilsBaseClass.addonExecuteContext executeContext = new CPUtilsBaseClass.addonExecuteContext {
                        addonType = CPUtilsBaseClass.addonContext.ContextPage,
                        cssContainerClass = "",
                        cssContainerId = "",
                        hostRecord = new CPUtilsBaseClass.addonExecuteHostRecordContext {
                            contentName = "",
                            fieldName = "",
                            recordId = 0
                        },
                        errorContextMessage = "calling default route addon [" + core.domain.defaultRouteId + "] during execute route method"
                    };
                    string routeAddonResult = core.addon.execute(routeAddon, executeContext);
                    //
                    // -- anonymous page cache store decision, and the per-visit cookie test when it was left out of the render
                    return PageCacheController.afterRender(core, routeAddon, routeAddonResult);
                }
                //
                // -- unrecognized route and no default route
                logger.Warn($"{core.logCommonMessage}, executeRoute called with an unknown route [" + requestedRoute + "], and no default route is set to handle it. Go to the admin site, open preferences and set a detault route. Typically this is Page Manager for websites or an authorization error for remote applications.");
                return "Unknown command";
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                return "";
            } finally {
                //
                // -- the page cache detectors are only armed between lookup and store
                PageCacheController.disarm(core);
                LogController.log(core, "CoreController executeRoute, exit", BaseClasses.CPLogBaseClass.LogLevel.Trace);
            }
        }
        //
        /// <summary>
        /// Execute a route from the dictionary. return true if route was found, false if not
        /// route Dictionary (addons, admin, link forwards, link alias), from full route to first segment one at a time
        /// route /this/and/that would first test /this/and/that, then test /this/and, then test /this
        /// </summary>
        /// <param name="core"></param>
        /// <param name="normalizedRequestedRoute">This is the normalized manipulated relative url with no leading slash that should match the route table</param>
        /// <param name="returnResult">This is the actual pathpage the was requested from the server. Needed bacause if this is a link-alias, and the case is wrong, we may redirect to the correct case.</param>
        /// <returns></returns>
        public static bool tryExecuteRouteDictionary(CoreController core, string normalizedRequestedRoute, string requestedUrlPathPage, ref string returnResult) {
            return tryExecuteRouteDictionary(core, normalizedRequestedRoute, requestedUrlPathPage, false, ref returnResult);
        }
        //
        /// <summary>
        /// Execute a route from the dictionary. isRecursion is true when called again for a link alias replacement url
        /// (pageAliasRedirectMethod 0); then requestedUrlPathPage is made up and the page cache canonical flag is never set (S0 C2).
        /// </summary>
        private static bool tryExecuteRouteDictionary(CoreController core, string normalizedRequestedRoute, string requestedUrlPathPage, bool isRecursion, ref string returnResult) {
            try {
                //
                logger.Debug($"{core.logCommonMessage}, tryExecuteRouteDictionary enter, requestedRoute [{normalizedRequestedRoute}], requestedPathPage [{requestedUrlPathPage}]");
                //
                string normalizedWorkingRoute = normalizedRequestedRoute;
                bool routeFound = false;
                int routeCnt = 100;
                do {
                    routeFound = core.routeMap.routeDictionary.ContainsKey(normalizedWorkingRoute);
                    if (routeFound) {
                        break;
                    }
                    if (normalizedWorkingRoute.IndexOf("/") < 0) {
                        break;
                    }
                    normalizedWorkingRoute = normalizedWorkingRoute.left(normalizedWorkingRoute.LastIndexOf("/", StringComparison.InvariantCulture));
                    routeCnt -= 1;
                } while ((routeCnt > 0) && (!routeFound));
                if (!routeFound) {
                    //
                    logger.Debug($"{core.logCommonMessage}, tryExecuteRouteDictionary, exit route not found.");
                    //
                    return false;
                }
                //
                // -- execute route
                RouteMapModel.RouteClass route = core.routeMap.routeDictionary[normalizedWorkingRoute];
                switch (route.routeType) {
                    case RouteMapModel.RouteTypeEnum.admin: {
                            //
                            logger.Debug($"{core.logCommonMessage}, tryExecuteRouteDictionary, execute route, admin.");
                            core.doc.pageCacheRouteType = nameof(RouteMapModel.RouteTypeEnum.admin);
                            //
                            // -- admin site, force platform to 4 until layouts upgraded
                            core.siteProperties.htmlPlatformOverride = 5;
                            //
                            AddonModel addon = core.cacheRuntime.addonCache.create(addonGuidAdminSite);
                            if (addon == null) {
                                logger.Error(new GenericException("The admin site addon could not be found by guid [" + addonGuidAdminSite + "]."), $"{core.logCommonMessage}");
                                returnResult = "The default admin site addon could not be found. Please run an upgrade on this application to restore default services (command line> cc -a appName -r )";
                                return true;
                            } else {
                                returnResult = core.addon.execute(addon, new CPUtilsBaseClass.addonExecuteContext {
                                    addonType = CPUtilsBaseClass.addonContext.ContextAdmin,
                                    errorContextMessage = "calling admin route [" + addonGuidAdminSite + "] during execute route method"
                                });
                                return true;
                            }
                        }
                    case RouteMapModel.RouteTypeEnum.remoteMethod: {
                            //
                            // -- these are urls that map directly to remote method addons (marked as "remote method")
                            // -- these urls do not support canonic tags
                            //
                            logger.Debug($"{core.logCommonMessage}, tryExecuteRouteDictionary, execute route, remoteMethod, remoteMethodAddonId [{route.remoteMethodAddonId}].");
                            core.doc.pageCacheRouteType = nameof(RouteMapModel.RouteTypeEnum.remoteMethod);
                            //
                            //
                            // -- remote method
                            returnResult = tryExecuteRouteDictionary_remoteMethod(core, returnResult, route);
                            return true;
                        }
                    case RouteMapModel.RouteTypeEnum.linkAlias: {
                            //
                            // -- link alias routes are human readable urls created for pages, and for pages with many variations like blog articles that have their own url
                            // -- they are translated into querystring equivalents for the page manager to process
                            // -- they DO NOT support concatinated slash parameters after the link alias
                            //
                            logger.Debug($"{core.logCommonMessage}, tryExecuteRouteDictionary, execute route, linkAlias, linkAliasId [{route.linkAliasId}].");
                            //
                            // - link alias
                            // -- either redirect to the most current route for an entry, or setup doc properties for the default route
                            // -- all the query string values have already been added to doc properties, so do not over write them.
                            // -- consensus is that since the link alias (permalink, long-tail url, etc) comes first on the left, that the querystring should override
                            // -- so http://www.mySite.com/My-Blog-Post?bid=9 means use the bid not the bid from the link-alias
                            //
                            // -- redirect if replacement url, and if current url does not match the conical url
                            string normalizedWorkingUrl = $"/{normalizedWorkingRoute}";
                            string replacementUrl = route.linkAliasRedirect;
                            if (string.IsNullOrEmpty(replacementUrl) && (!requestedUrlPathPage.Equals(normalizedWorkingUrl))) {
                                replacementUrl = normalizedWorkingUrl;
                            }
                            if (!string.IsNullOrEmpty(replacementUrl)) {
                                //
                                // -- the current url needs to be replaced (it is a redirect or it is not the most current link-alias)
                                switch (core.siteProperties.pageAliasRedirectMethod) {
                                    case 1: {
                                            //
                                            // -- permanent redirect
                                            if (!string.IsNullOrEmpty(core.cpParent.Request.QueryString)) { replacementUrl += "?" + core.cpParent.Request.QueryString; }
                                            core.webServer.redirect(replacementUrl, "Page URL, older link forward to primary link.", false, true, true);
                                            return true;
                                        }
                                    case 2: {
                                            //
                                            // -- temporary redirect
                                            if (!string.IsNullOrEmpty(core.cpParent.Request.QueryString)) { replacementUrl += "?" + core.cpParent.Request.QueryString; }
                                            core.webServer.redirect(replacementUrl, "Page URL, older link forward to primary link.", false, true, false);
                                            return true;
                                        }
                                    default: {
                                            //
                                            // -- set the canonical tag
                                            string qsSuffix = (route.linkAliasQSList != null && route.linkAliasQSList.Count > 0)
                                                ? string.Join("&", route.linkAliasQSList.Select(nv => $"{nv.name}={nv.value}"))
                                                : "";
                                            addCanonicalTag(core, route.linkAliasPageId, qsSuffix, replacementUrl);
                                            //
                                            // -- no redirect, return the result from the new route
                                            string normalizedLinkAliasRedirect = normalizeRoute(replacementUrl);
                                            //string normalizedLinkAliasRedirect = normalizeRoute(route.linkAliasRedirect);
                                            if (tryExecuteRouteDictionary(core, normalizedLinkAliasRedirect, $"/{normalizedLinkAliasRedirect}", true, ref returnResult)) {
                                                //if (tryExecuteRouteDictionary(core, normalizedLinkAliasRedirect, route.linkAliasRedirect, ref returnResult)) {
                                                return true;
                                            }
                                            //
                                            // -- This page forwards to another, and the other is not a link alias
                                            return false;
                                        }
                                }
                            }
                            //
                            // -- link alias with no redirect, set the bid and qs in doc properties for the default route to process
                            {
                                //
                                // -- always include canonical tag, even when the current url is the canonical url
                                string qsSuffix = (route.linkAliasQSList != null && route.linkAliasQSList.Count > 0)
                                    ? string.Join("&", route.linkAliasQSList.Select(nv => $"{nv.name}={nv.value}"))
                                    : "";
                                addCanonicalTag(core, route.linkAliasPageId, qsSuffix);
                            }
                            //
                            // -- page cache canonical route (S0 C2): only the real request path, exactly (ordinal) the alias, and never in the
                            // -- recursion for a replacement url, where the requested path is made up
                            if (!isRecursion && string.Equals(core.webServer.requestPathPage, normalizedWorkingUrl, StringComparison.Ordinal)) {
                                core.doc.pageCacheCanonicalRoute = true;
                                core.doc.pageCacheCanonicalPageId = route.linkAliasPageId;
                            }
                            core.docProperties.setProperty("bid", route.linkAliasPageId);
                            if (route.linkAliasQSList != null) {
                                foreach (NameValueModel nameValue in route.linkAliasQSList) {
                                    core.docProperties.setProperty(nameValue.name, nameValue.value);
                                }
                            }
                            return false;
                        }
                    case RouteMapModel.RouteTypeEnum.linkForward: {
                            //
                            logger.Debug($"{core.logCommonMessage}, tryExecuteRouteDictionary, execute route, linkForward, linkAliasId [{route.linkForwardId}].");
                            //
                            //
                            // -- link forward
                            LinkForwardModel linkForward = DbBaseModel.create<LinkForwardModel>(core.cpParent, route.linkForwardId);
                            returnResult = core.webServer.redirect(linkForward.destinationLink, "Link Forward #" + linkForward.id + ", " + linkForward.name);
                            return true;
                        }
                    default: {
                            //
                            logger.Debug($"{core.logCommonMessage}, tryExecuteRouteDictionary, execute route, route found but type not valid, route.routeType [{route.routeType}].");
                            //
                            return false;
                        }
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }

        //
        //====================================================================================================
        /// <summary>
        /// Page cache: the type of the route the dictionary walk would select for a normalized route (the same walk as
        /// tryExecuteRouteDictionary, without executing anything), or null when no route matches.
        /// </summary>
        internal static RouteMapModel.RouteTypeEnum? peekRouteType(CoreController core, string normalizedRequestedRoute) {
            string normalizedWorkingRoute = normalizedRequestedRoute ?? "";
            var routeDictionary = core.routeMap?.routeDictionary;
            if (routeDictionary == null) { return null; }
            int routeCnt = 100;
            while (routeCnt > 0) {
                if (routeDictionary.TryGetValue(normalizedWorkingRoute, out RouteMapModel.RouteClass route)) { return route?.routeType; }
                if (normalizedWorkingRoute.IndexOf("/") < 0) { return null; }
                normalizedWorkingRoute = normalizedWorkingRoute.left(normalizedWorkingRoute.LastIndexOf("/", StringComparison.InvariantCulture));
                routeCnt -= 1;
            }
            return null;
        }
        //
        /// <summary>
        /// Execute a remote method addon. CSRF protection for remote methods relies on
        /// SameSite=Lax session cookies (set in WebServerController.addResponseCookie).
        /// SameSite=Lax prevents browsers from sending session cookies on cross-origin
        /// POST requests, so a malicious page cannot forge authenticated POST submissions.
        /// All state-changing remote methods consume POST data, not GET parameters.
        /// </summary>
        private static string tryExecuteRouteDictionary_remoteMethod(CoreController core, string returnResult, RouteMapModel.RouteClass route) {
            AddonModel addon = core.cacheRuntime.addonCache.create(route.remoteMethodAddonId);
            if (addon == null) {
                logger.Error(new GenericException("The addon for remoteMethodAddonId [" + route.remoteMethodAddonId + "] could not be opened."), $"{core.logCommonMessage}");
            } else {
                CPUtilsBaseClass.addonExecuteContext executeContext = new CPUtilsBaseClass.addonExecuteContext {
                    addonType = CPUtilsBaseClass.addonContext.ContextRemoteMethodJson,
                    cssContainerClass = "",
                    cssContainerId = "",
                    hostRecord = new CPUtilsBaseClass.addonExecuteHostRecordContext {
                        contentName = core.docProperties.getText("hostcontentname"),
                        fieldName = "",
                        recordId = core.docProperties.getInteger("HostRecordID")
                    },
                    errorContextMessage = "calling remote method addon [" + route.remoteMethodAddonId + "] during execute route method"
                };
                returnResult = core.addon.execute(addon, executeContext);
            }

            return returnResult;
        }

        //
        /// <summary>
        /// legacy method=login
        /// </summary>
        /// <param name="core"></param>
        /// <param name="requestedRoute"></param>
        /// <param name="returnResult"></param>
        /// <returns></returns>
        public static bool tryExecuteMethodRoute(CoreController core, string requestedRoute, ref string returnResult) {
            try {
                //
                // -- legacy methods=
                string HardCodedPage = core.docProperties.getText(RequestNameHardCodedPage);
                if (string.IsNullOrEmpty(HardCodedPage)) { return false; }
                //
                // -- block search-engine indexing for all method= URLs (login, OTP, etc.)
                core.doc.noFollow = true;
                switch (GenericController.toLCase(HardCodedPage)) {
                    case HardCodedPageLogout: {
                            //
                            // -- logout intercept
                            (new Contensive.Processor.Addons.Primitives.ProcessLogoutMethodClass()).Execute(core.cpParent);
                            //
                            // -- redirect to the route without the method
                            string routeWithoutQuery = modifyLinkQuery(core.webServer.requestUrlSource, "method", "", false);
                            core.webServer.redirect(routeWithoutQuery, "Redirect to route without 'method' because login was successful.");
                            returnResult = string.Empty;
                            return true;
                        }
                    case HardCodedPageResourceLibrary: {
                            //
                            returnResult = (new Contensive.Processor.Addons.Primitives.ProcessResourceLibraryMethodClass()).Execute(core.cpParent).ToString();
                            return true;
                        }
                    case HardCodedPageLoginDefault: {
                            //
                            if (core.session.isAuthenticated) {
                                //
                                // -- if authenticated, redirect to the route without the method
                                string routeWithoutQuery = modifyLinkQuery(core.webServer.requestUrlSource, "method", "", false);
                                core.webServer.redirect(routeWithoutQuery, "Redirect to route without 'method' because login was successful.");
                                returnResult = string.Empty;
                            }
                            //
                            // -- default login page
                            returnResult = core.addon.execute(addonGuidLoginPage, new CPUtilsBaseClass.addonExecuteContext {
                                addonType = CPUtilsBaseClass.addonContext.ContextPage,
                                argumentKeyValuePairs = new Dictionary<string, string> {
                                            { "Force Default Login", "true" }
                                        },
                                forceHtmlDocument = true,
                                errorContextMessage = "executing method=loginDefault"
                            });
                            return true;
                        }
                    case HardCodedPageLogin: {
                            //
                            if (core.session.isAuthenticated) {
                                //
                                // -- if authenticated, redirect to the route without the method
                                string routeWithoutQuery = modifyLinkQuery(core.webServer.requestUrlSource, "method", "", false);
                                core.webServer.redirect(routeWithoutQuery, "Redirect to route without 'method' because login was successful.");
                                returnResult = string.Empty;
                            }
                            //
                            // -- process the login method, or return the login form
                            core.doc.continueProcessing = false;
                            returnResult = core.addon.execute(core.cacheRuntime.addonCache.create(addonGuidLoginPage), new CPUtilsBaseClass.addonExecuteContext {
                                addonType = CPUtilsBaseClass.addonContext.ContextPage,
                                argumentKeyValuePairs = new Dictionary<string, string> {
                                            { "Force Default Login", "false" }
                                        },
                                forceHtmlDocument = true,
                                errorContextMessage = "executing method=login"
                            });
                            return true;
                        }
                    case HardCodedPageLoginByEmailOtp: {
                            //
                            if (core.session.isAuthenticated) {
                                //
                                // -- if authenticated, redirect to the route without the method
                                string routeWithoutQuery = modifyLinkQuery(core.webServer.requestUrlSource, "method", "", false);
                                core.webServer.redirect(routeWithoutQuery, "Redirect to route without 'method' because user is already authenticated.");
                                returnResult = string.Empty;
                            }
                            //
                            // -- process the login-by-email-otp method, or return the otp email form
                            core.doc.continueProcessing = false;
                            returnResult = core.addon.execute(core.cacheRuntime.addonCache.create(addonGuidLoginPage), new CPUtilsBaseClass.addonExecuteContext {
                                addonType = CPUtilsBaseClass.addonContext.ContextPage,
                                argumentKeyValuePairs = new Dictionary<string, string> {
                                            { "Force Default Login", "false" }
                                        },
                                forceHtmlDocument = true,
                                errorContextMessage = "executing method=loginbyemailotp"
                            });
                            return true;
                        }
                    case HardCodedPageLogoutLogin: {
                            //
                            returnResult = (new Contensive.Processor.Addons.Primitives.ProcessLogoutLoginMethodClass()).Execute(core.cpParent).ToString();
                            return true;
                        }
                    case HardCodedPageSiteExplorer: {
                            //
                            returnResult = (new Contensive.Processor.Addons.Primitives.ProcessSiteExplorerMethodClass()).Execute(core.cpParent).ToString();
                            return true;
                        }
                    case HardCodedPageRedirect: {
                            //
                            returnResult = (new Contensive.Processor.Addons.Primitives.ProcessRedirectMethodClass()).Execute(core.cpParent).ToString();
                            return true;
                        }
                    case HardCodedPageExportAscii: {
                            //
                            returnResult = (new Contensive.Processor.Addons.Primitives.ProcessExportAsciiMethodClass()).Execute(core.cpParent).ToString();
                            return true;
                        }
                    default: {
                            return false;
                        }
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        /// <summary>
        /// try built in form process. 
        /// Here, the output will be added to the result for true or false return
        /// true return means page is complete 
        /// </summary>
        /// <param name="core"></param>
        /// <param name="normalizedRoute"></param>
        /// <param name="returnResult"></param>
        /// <returns></returns>
        public static void processBuiltInForms(CoreController core, string userErrorMessage) {
            try {
                string formType = core.docProperties.getText(core.docProperties.getText("ccformsn") + "type");
                if (string.IsNullOrEmpty(formType)) { return; }
                //
                // set the meta content flag to show it is not needed for the head tag
                switch (formType) {
                    // -- moved to default-auth-event during core construction
                    //case FormTypeLogin:
                    //case "l09H58a195": {
                    //        //
                    //        string requestUsername = core.cpParent.Doc.GetText("username");
                    //        string requestPassword = core.cpParent.Doc.GetText("password");
                    //        bool requestIncludesPassword = core.cpParent.Doc.IsProperty("password");
                    //        LoginWorkflowController.processLogin(core, requestUsername, requestPassword, requestIncludesPassword, ref userErrorMessage);
                    //        return;
                    //    }
                    case FormTypeToolsPanel: {
                            //
                            (new Contensive.Processor.Addons.Primitives.processFormToolsPanelClass()).Execute(core.cpParent);
                            return;
                        }
                    case FormTypeSiteStyleEditor: {
                            //
                            (new Contensive.Processor.Addons.EditControls.ProcessSiteStyleEditorClass()).Execute(core.cpParent);
                            return;
                        }
                    case FormTypeHelpBubbleEditor: {
                            //
                            (new Contensive.Processor.Addons.EditControls.processHelpBubbleEditorClass()).Execute(core.cpParent);
                            return;
                        }
                    case FormTypeRegister: {
                            //
                            RegisterController.processRegisterForm(core);
                            return;
                        }
                    default: {
                            return;
                        }
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }
}