using Contensive.Models.Db;
using Contensive.Processor.Models.Domain;
using NLog;
using System;
using System.Collections.Generic;
using static Contensive.Processor.Constants;
//
namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// Anonymous page cache (design 6, Option A, default-deny). Lookup after the staging gate in RouteController.executeRoute,
    /// store after the Page Manager default route, epoch bump at the end of the request (CoreController.dispose).
    /// Rules are in PageCachePolicy, mechanics in PageCacheEngine; this class only reads core and calls them.
    /// Mode off (default): nothing but the mode read. Mode observe: detectors armed, store decision logged, but never serves, stores or strips.
    /// Observe does bump the epoch (editor saves, invalidateAll), as on does (S4 m1, accepted by Jay 2026-12-01): harmless, and it drops entries left from an earlier on period.
    /// Every public method has its own try/catch: any exception is a miss and no store (M5), logged at Warn.
    /// </summary>
    internal static class PageCacheController {
        //
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        /// <summary>
        /// Observe mode report, one Info line per aggregated group (see PageCacheObserveAggregator). Route it with an NLog rule for "Contensive.PageCache".
        /// </summary>
        private static readonly Logger observeLogger = LogManager.GetLogger("Contensive.PageCache");
        private static readonly PageCacheObserveAggregator observeAggregator = new PageCacheObserveAggregator();
        //
        // -- site properties
        internal const string spPageCacheMode = "Page Cache Mode";
        internal const string spPageCacheSeconds = "Page Cache Seconds";
        internal const string spPageCacheMaxKb = "Page Cache Max Kb";
        internal const string spPageCacheIgnoreQueryKeys = "Page Cache Ignore Query Keys";
        internal const string spPageCacheIgnoreCookies = "Page Cache Ignore Cookies";
        //
        //====================================================================================================
        /// <summary>
        /// IPageCacheStore over core.cache, with bare key names (the cache adds the app prefix itself).
        /// S0 C15: CacheController counts an exception while reading the global invalidation date as a hit. The global date is read
        /// here first, and any exception makes the read throw, which the engine turns into a miss (fail closed).
        /// </summary>
        private sealed class CoreStore : IPageCacheStore {
            private readonly CacheController cache;
            public CoreStore(CoreController core) : this(core.cache) { }
            public CoreStore(CacheController cache) { this.cache = cache; }
            public string read(string key) {
                if (!cache.tryReadGlobalInvalidationDate()) { throw new InvalidOperationException("page cache, global invalidation date could not be read"); }
                return cache.getText(key);
            }
            public void write(string key, string value, DateTime invalidationDate) {
                cache.storeObject(key, value, invalidationDate);
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// The site property Page Cache Mode. Unknown values are off.
        /// </summary>
        internal static PageCacheMode getMode(CoreController core) {
            return PageCachePolicy.parseMode(core.siteProperties.getText(spPageCacheMode, "off"));
        }
        //
        //====================================================================================================
        /// <summary>
        /// S0 C8: Redis is configured but not connected for this request (back-off, or the shared connection is reconnecting).
        /// Each server would then serve and bump from its own memory tier, so the page cache is skipped for the request.
        /// </summary>
        internal static bool isRemoteCacheUnavailable(CoreController core) {
            if (!core.serverConfig.enableRemoteCache) { return false; }
            bool initialized = core.cache.remoteCacheInitialized;
            bool? isConnected = initialized ? core.cache.redisConnection?.IsConnected : null;
            return PageCachePolicy.isRemoteCacheUnavailable(true, initialized, isConnected);
        }
        //
        //====================================================================================================
        /// <summary>
        /// S4 m4 (design D8, F2: memory or file tier): enableRemoteCache with enableLocalMemoryCache or enableLocalFileCache refuses mode on (no serve, no store); observe is not refused
        /// (it never serves). The reason is logged once per process at Warn, in observe and on, so it is seen before on is switched on.
        /// </summary>
        internal static bool isMemoryTierRefused(CoreController core, PageCacheMode mode) {
            if (mode == PageCacheMode.off) { return false; }
            if (!PageCachePolicy.isLocalTierInFrontOfRemoteCache(core.serverConfig.enableRemoteCache, core.serverConfig.enableLocalMemoryCache, core.serverConfig.enableLocalFileCache)) { return false; }
            if (System.Threading.Interlocked.Exchange(ref memoryTierWarningLogged, 1) == 0) {
                logger.Warn($"{core.logCommonMessage},page cache, mode on is refused on this server: {memoryTierRefusedReason}. Turn off enableLocalMemoryCache and enableLocalFileCache in the server config to use the page cache.");
            }
            return mode == PageCacheMode.on;
        }
        internal const string memoryTierRefusedReason = "a local cache tier (memory or file) is enabled with the remote cache (D8)";
        private static int memoryTierWarningLogged;
        //
        //====================================================================================================
        /// <summary>
        /// Lookup point (RouteController.executeRoute, after the staging gate). Returns true with the response when the request is served
        /// from the cache (mode on only). Otherwise false: in mode on the header and server-variable doc properties are stripped (B1, D4 c),
        /// the cookie test is moved out of the render (step 8) and the detectors are armed; in mode observe only the detectors are armed.
        /// </summary>
        public static bool tryLookup(CoreController core, string routeOverride, string routeRequest, string requestedRoute, out string response) {
            response = null;
            try {
                PageCacheMode mode = getMode(core);
                if (mode == PageCacheMode.off) { return false; }
                //
                // -- eligibility (design 6.2)
                PageCacheRequestDecision requestDecision = PageCachePolicy.getRequestDecision(getRequestFacts(core, mode, routeOverride, routeRequest, requestedRoute));
                if (!requestDecision.eligible) {
                    logger.Trace($"{core.logCommonMessage},page cache, request not eligible, reason [{requestDecision.reason}]");
                    observeNotEligible(core, mode, requestDecision.reason);
                    return false;
                }
                if (!PageCachePolicy.isSessionEligible(core.session.isAuthenticated, core.session.user?.personTypeId ?? 0, core.session.user?.admin ?? false, core.session.user?.developer ?? false, core.doc.visitPropertyAllowDebugging)) {
                    logger.Trace($"{core.logCommonMessage},page cache, session not eligible");
                    observeNotEligible(core, mode, "session not eligible");
                    return false;
                }
                if (!PageCachePolicy.isDocEligible(core.doc.continueProcessing, core.webServer.httpContext?.Response?.redirectUrl, core.doc.userErrorList.Count)) {
                    logger.Trace($"{core.logCommonMessage},page cache, doc not eligible");
                    observeNotEligible(core, mode, "doc not eligible");
                    return false;
                }
                if (isRemoteCacheUnavailable(core)) {
                    logger.Debug($"{core.logCommonMessage},page cache, skipped because remote cache is configured but not connected");
                    observeNotEligible(core, mode, "remote cache not connected");
                    return false;
                }
                if (isMemoryTierRefused(core, mode)) {
                    logger.Trace($"{core.logCommonMessage},page cache, skipped because a local cache tier (memory or file) is enabled with the remote cache (D8)");
                    observeNotEligible(core, mode, memoryTierRefusedReason);
                    return false;
                }
                //
                var state = new PageCacheRequestState {
                    mode = mode,
                    key = PageCachePolicy.getCacheKey(core.webServer.requestSecure, core.webServer.requestDomain, core.webServer.requestPathPage, core.session.visit?.mobile ?? false),
                    requestDecision = requestDecision,
                    responseHeaderStartCount = core.webServer.httpContext?.Response?.headers?.Count ?? 0
                };
                if (mode == PageCacheMode.observe) {
                    //
                    // -- observe never serves, stores or strips. Arm the detectors so the store decision can be reported
                    arm(core, state, false);
                    return false;
                }
                //
                // -- mode on: lookup
                PageCacheLookupResult lookup = PageCacheEngine.lookup(new CoreStore(core), state.key, DateTime.UtcNow, core.dateTimeNowMockable, getTtlSeconds(core));
                if (lookup.hit) {
                    response = buildHitResponse(core, lookup.entry);
                    core.doc.pageCacheHit = true;
                    core.doc.pageCacheOutcome = "hit";
                    logger.Debug($"{core.logCommonMessage},page cache, hit, key [{PageCachePolicy.sanitizeForLog(state.key, 256)}], page [{lookup.entry.pageId}]");
                    return true;
                }
                logger.Trace($"{core.logCommonMessage},page cache, miss, key [{PageCachePolicy.sanitizeForLog(state.key, 256)}], reason [{lookup.reason}]");
                state.epoch = lookup.epoch;
                state.lookupFailed = lookup.failed;
                //
                // -- B1: header values must not drive the render of a page that may be stored
                core.docProperties.removeByType(DocPropertyModel.DocPropertyTypesEnum.header, DocPropertyModel.DocPropertyTypesEnum.serverVariable);
                arm(core, state, true);
                return false;
            } catch (Exception ex) {
                logger.Warn(ex, $"{core.logCommonMessage},page cache lookup failed, continuing without the page cache");
                disarm(core);
                core.doc.pageCacheState = null;
                response = null;
                return false;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Store point (RouteController.executeRoute, after the default route addon). Decides whether the render is stored (mode on) or
        /// would be stored (observe, logged only), then adds the per-visit cookie test to this response if it was moved out of the render.
        /// Returns the response to send. The stored entry is built from the clean render, before any injection (S0 C5).
        /// </summary>
        public static string afterRender(CoreController core, AddonModel routeAddon, string renderResult) {
            string result = renderResult ?? "";
            PageCacheRequestState state = core?.doc?.pageCacheState;
            if (state == null || !core.doc.pageCacheArmed) {
                disarm(core);
                return renderResult;
            }
            try {
                //
                // -- disarm first so nothing below trips a detector
                disarm(core);
                PageCacheStoreDecision decision = PageCachePolicy.getStoreDecision(getStoreFacts(core, state, result));
                bool isPageManager = routeAddon != null && addonGuidPageManager.Equals(routeAddon.ccguid ?? "", StringComparison.OrdinalIgnoreCase);
                if (!isPageManager) {
                    decision.reasons.Add("route addon is not the page manager");
                    decision.store = false;
                }
                if (state.mode == PageCacheMode.on && (state.lookupFailed || string.IsNullOrEmpty(state.epoch))) {
                    decision.reasons.Add("lookup failed or no epoch");
                    decision.store = false;
                }
                core.doc.pageCacheStoreReasons.Clear();
                core.doc.pageCacheStoreReasons.AddRange(decision.reasons);
                if (decision.store && state.mode == PageCacheMode.on) {
                    var entry = new PageCacheEntry(
                        result,
                        core.webServer.responseContentType,
                        PageCacheEngine.getHeadersAddedSince(getResponseHeaders(core), state.responseHeaderStartCount),
                        core.doc.pageController.page?.id ?? 0,
                        core.doc.htmlMetaContent_TitleList.Count > 0 ? core.doc.htmlMetaContent_TitleList[0].content : "",
                        state.epoch,
                        DateTime.UtcNow);
                    bool stored = PageCacheEngine.store(new CoreStore(core), state.key, entry, core.dateTimeNowMockable, getTtlSeconds(core));
                    core.doc.pageCacheOutcome = stored ? "stored" : "store-failed";
                    logger.Debug($"{core.logCommonMessage},page cache, store [{stored}], key [{PageCachePolicy.sanitizeForLog(state.key, 256)}], page [{entry.pageId}]");
                } else if (state.mode == PageCacheMode.observe) {
                    observeRender(core, state, decision);
                } else {
                    core.doc.pageCacheOutcome = "not-stored";
                    logger.Debug($"{core.logCommonMessage},page cache, not stored, key [{PageCachePolicy.sanitizeForLog(state.key, 256)}], reasons [{string.Join("; ", decision.reasons)}]");
                }
            } catch (Exception ex) {
                logger.Warn(ex, $"{core.logCommonMessage},page cache store failed, the page is returned but not stored");
            }
            //
            // -- step 8: the cookie test was left out of the render, add it to this response only
            try {
                if (core.doc.pageCacheCookieTestSkipped) { result = PageCacheEngine.injectBeforeBodyEnd(result, getCookieTestFragment(core)); }
            } catch (Exception ex) {
                logger.Warn(ex, $"{core.logCommonMessage},page cache, cookie test injection failed");
            }
            return result;
        }
        //
        //====================================================================================================
        /// <summary>
        /// A request that is not eligible (tryLookup): sets the profiler outcome, and in observe mode counts it by reason, no page id (the page is not rendered yet). Never throws.
        /// </summary>
        private static void observeNotEligible(CoreController core, PageCacheMode mode, string reason) {
            if (mode == PageCacheMode.off) { return; }
            core.doc.pageCacheOutcome = PageCacheObserveAggregator.decisionNotEligible;
            if (mode != PageCacheMode.observe) { return; }
            try {
                writeObserveLines(observeAggregator.record(DateTime.UtcNow, core.appConfig?.name ?? "", 0, PageCacheObserveAggregator.decisionNotEligible, new[] { reason }, null));
            } catch (Exception ex) {
                logger.Warn(ex, $"{core.logCommonMessage},page cache observe logging failed");
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Observe mode, a rendered request (afterRender). Decision is would-not-store (with the block reasons and the names of the addons
        /// that are not page cache safe), would-store (first time this process saw the key) or would-serve (the key was already counted as
        /// would-store inside the TTL). Observe never reads or writes page entries in the real cache (only the epoch bump writes, see the class summary), so would-serve is a simulation, see PageCacheObserveAggregator.
        /// </summary>
        private static void observeRender(CoreController core, PageCacheRequestState state, PageCacheStoreDecision decision) {
            try {
                DateTime nowUtc = DateTime.UtcNow;
                string scope = core.appConfig?.name ?? "";
                int pageId = core.doc.pageController.page?.id ?? 0;
                if (decision.store) {
                    string outcome = observeAggregator.simulateServe(scope, state.key, nowUtc, getTtlSeconds(core)) ? PageCacheObserveAggregator.decisionWouldServe : PageCacheObserveAggregator.decisionWouldStore;
                    core.doc.pageCacheOutcome = outcome;
                    writeObserveLines(observeAggregator.record(nowUtc, scope, pageId, outcome, null, null));
                    return;
                }
                var addonNames = new List<string>();
                var addonCache = core.cacheRuntime.addonCache;
                foreach (int addonId in decision.unflaggedAddonIds) {
                    AddonModel addon = addonCache?.create(addonId);
                    addonNames.Add(addon != null && !string.IsNullOrEmpty(addon.name) ? addon.name : $"addon id {addonId}");
                }
                core.doc.pageCacheOutcome = PageCacheObserveAggregator.decisionWouldNotStore;
                writeObserveLines(observeAggregator.record(nowUtc, scope, pageId, PageCacheObserveAggregator.decisionWouldNotStore, decision.reasons, addonNames));
            } catch (Exception ex) {
                logger.Warn(ex, $"{core.logCommonMessage},page cache observe logging failed");
            }
        }
        //
        private static void writeObserveLines(List<string> lines) {
            if (lines == null) { return; }
            foreach (string line in lines) { observeLogger.Info(line); }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Disarm the detectors (also called from executeRoute's finally, so a route that returns early never leaves them armed).
        /// </summary>
        public static void disarm(CoreController core) {
            if (core?.doc == null) { return; }
            core.doc.pageCacheArmed = false;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Ask for an epoch bump at the end of this request (S0 C10, clipboard paste).
        /// </summary>
        public static void requestEpochBump(CoreController core) {
            if (core?.doc == null) { return; }
            core.doc.pageCacheEpochBumpRequested = true;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Bump the epoch now. Clock independent, so a fixed or un-flagged addon takes effect at once on every server. Does nothing in mode off. Never throws.
        /// Every CacheController.invalidateAll bumps through the overload with the cache (S4 m3: installs, build, metadata, tools, cp.Cache.ClearAll/InvalidateAll).
        /// </summary>
        public static void bumpEpoch(CoreController core, string reason) {
            bumpEpoch(core, reason, false);
        }
        //
        /// <summary>
        /// Bump the epoch through the given cache (CacheController.invalidateAll passes itself). Does nothing in mode off. Never throws.
        /// </summary>
        internal static void bumpEpoch(CoreController core, CacheController cache, string reason) {
            try {
                if (core == null || cache == null) { return; }
                if (getMode(core) == PageCacheMode.off) { return; }
                bool bumped = PageCacheEngine.bumpEpoch(new CoreStore(cache), core.dateTimeNowMockable);
                logger.Debug($"{core.logCommonMessage},page cache, epoch bump [{bumped}], reason [{reason}]");
            } catch (Exception ex) {
                logger.Warn(ex, $"{core?.logCommonMessage},page cache epoch bump failed, reason [{reason}]");
            }
        }
        //
        /// <summary>
        /// Bump the epoch now. With ignoreMode an explicit admin request (Clear Page Cache tool) bumps even in mode off, so entries stored
        /// in an earlier on period are not served if the mode is switched on again. Never throws.
        /// </summary>
        public static void bumpEpoch(CoreController core, string reason, bool ignoreMode) {
            try {
                if (core == null) { return; }
                if (!ignoreMode && getMode(core) == PageCacheMode.off) { return; }
                bool bumped = PageCacheEngine.bumpEpoch(new CoreStore(core), core.dateTimeNowMockable);
                logger.Debug($"{core.logCommonMessage},page cache, epoch bump [{bumped}], reason [{reason}]");
            } catch (Exception ex) {
                logger.Warn(ex, $"{core?.logCommonMessage},page cache epoch bump failed, reason [{reason}]");
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// End-of-request epoch rule (design 6.4, S0 C9, C10), called from CoreController.dispose before the viewing insert.
        /// Never throws.
        /// </summary>
        public static void onRequestEnd(CoreController core) {
            try {
                if (core?.doc == null || core.session == null || core.webServer?.httpContext == null) { return; }
                //
                // -- S4 m2: mode off returns before the rule runs any query (isAuthenticatedContentManager)
                PageCacheMode mode = getMode(core);
                if (mode == PageCacheMode.off) { return; }
                bool isAdminRoute = core.doc.pageCacheRouteType == nameof(RouteMapModel.RouteTypeEnum.admin);
                bool isRemoteMethodRoute = core.doc.pageCacheRouteType == nameof(RouteMapModel.RouteTypeEnum.remoteMethod);
                bool bump = PageCacheEngine.shouldBumpEpoch(
                    mode,
                    core.doc.pageCacheEpochBumpRequested,
                    core.session.isAuthenticated,
                    core.webServer.requestMethod,
                    isAdminRoute,
                    isRemoteMethodRoute,
                    () => core.session.isAuthenticatedContentManager());
                if (!bump) { return; }
                bumpEpoch(core, core.doc.pageCacheEpochBumpRequested ? "bump requested" : "authenticated editor request");
            } catch (Exception ex) {
                logger.Warn(ex, $"{core?.logCommonMessage},page cache end-of-request epoch rule failed");
            }
        }
        //
        //====================================================================================================
        //
        private static void arm(CoreController core, PageCacheRequestState state, bool skipCookieTest) {
            core.doc.pageCacheState = state;
            core.doc.pageCacheBlockReasons.Clear();
            core.doc.pageCacheAddonIds.Clear();
            //
            // -- S4 B1: addons that ran before the lookup (OnNewVisit, the authentication event) can add head tags, scripts or body html
            // -- to this document, so they count as executed in this render and must be page cache safe too
            foreach (int addonId in core.doc.addonsExecuted) { core.doc.pageCacheAddonIds.Add(addonId); }
            core.doc.pageCacheSkipCookieTest = skipCookieTest;
            core.doc.pageCacheArmed = true;
        }
        //
        private static int getTtlSeconds(CoreController core) {
            int seconds = core.siteProperties.getInteger(spPageCacheSeconds, PageCachePolicy.defaultTtlSeconds);
            return seconds > 0 ? seconds : PageCachePolicy.defaultTtlSeconds;
        }
        //
        private static List<KeyValuePair<string, string>> getResponseHeaders(CoreController core) {
            var result = new List<KeyValuePair<string, string>>();
            var headers = core.webServer.httpContext?.Response?.headers;
            if (headers == null) { return result; }
            foreach (HttpContextResponseHeader header in headers) {
                result.Add(new KeyValuePair<string, string>(header?.name ?? "", header?.value ?? ""));
            }
            return result;
        }
        //
        private static string getCookieTestFragment(CoreController core) {
            // -- the script carries the visit token, which must not reach the client of a header session
            if (core.session.isHeaderSession) { return ""; }
            if (!PageCacheEngine.allowCookieTest(core.siteProperties.disableSessionCookies, core.session.visit?.pageVisits ?? 0)) { return ""; }
            string token = SecurityController.encodeToken(core, core.session.visit.id, core.doc.profileStartTime.AddSeconds(30));
            return PageCacheEngine.getCookieTestScript(rnCookieDetect, token);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Build the response for a hit. The entry is only read. Headers are replayed, the viewing record gets the page id and title,
        /// and the cookie test is added for this visit when it is the first page of the visit.
        /// </summary>
        private static string buildHitResponse(CoreController core, PageCacheEntry entry) {
            foreach (PageCacheHeader header in entry.headers) {
                core.webServer.addResponseHeader(header.name, header.value);
            }
            if (!string.IsNullOrEmpty(entry.contentType)) { core.webServer.responseContentType = entry.contentType; }
            if (entry.pageId > 0) { core.doc.pageController.page = new PageContentModel { id = entry.pageId, name = entry.pageTitle }; }
            if (!string.IsNullOrEmpty(entry.pageTitle)) { core.doc.htmlMetaContent_TitleList.Add(new HtmlMetaClass { content = entry.pageTitle, addedByMessage = "page cache" }); }
            return PageCacheEngine.injectBeforeBodyEnd(entry.html, getCookieTestFragment(core));
        }
        //
        //====================================================================================================
        //
        private static PageCacheRequestFacts getRequestFacts(CoreController core, PageCacheMode mode, string routeOverride, string routeRequest, string requestedRoute) {
            var request = core.webServer.httpContext?.Request;
            RouteMapModel.RouteTypeEnum? routeType = RouteController.peekRouteType(core, requestedRoute);
            return new PageCacheRequestFacts {
                mode = mode,
                anonymousUserResponseId = core.siteProperties.anonymousUserResponseID,
                stagingGateActive = !string.IsNullOrWhiteSpace(core.siteProperties.stagingGatePassphrase),
                domainName = core.domain?.name ?? "",
                requestMethod = core.webServer.requestMethod,
                formCount = core.webServer.requestForm?.Count ?? 0,
                fileCount = request?.Files?.Count ?? 0,
                hasAuthorizationHeader = core.webServer.requestHeaders != null && core.webServer.requestHeaders.ContainsKey("Authorization"),
                routeOverride = routeOverride ?? "",
                remoteMethodAddonArgument = routeRequest ?? "",
                queryKeys = getQueryKeys(request),
                rawUrlHasFragment = PageCachePolicy.hasUrlFragment(request?.RawUrl),
                ignoreQueryKeys = core.siteProperties.getText(spPageCacheIgnoreQueryKeys, PageCachePolicy.defaultIgnoreQueryKeys),
                cookieNames = new List<string>(core.webServer.requestCookies.Keys),
                sessionCookieNames = getSessionCookieNames(core),
                ignoreCookiePrefixes = core.siteProperties.getText(spPageCacheIgnoreCookies, PageCachePolicy.defaultIgnoreCookiePrefixes),
                isAdminRoute = routeType == RouteMapModel.RouteTypeEnum.admin,
                isRemoteMethodOrLinkForwardRoute = routeType == RouteMapModel.RouteTypeEnum.remoteMethod || routeType == RouteMapModel.RouteTypeEnum.linkForward
            };
        }
        //
        /// <summary>
        /// S4 M1: the query segment names from the raw url (nameless segments included as empty names), plus the parsed query string keys
        /// (default-deny: a key in either list must be allowlisted).
        /// </summary>
        private static List<string> getQueryKeys(HttpContextRequest request) {
            List<string> result = PageCachePolicy.parseRawQueryKeys(request?.RawUrl);
            if (request?.QueryString != null) { result.AddRange(request.QueryString.Keys); }
            return result;
        }
        //
        internal static List<string> getSessionCookieNames(CoreController core) {
            string prefix = core.session.cookiePrefix;
            return new List<string> { $"{prefix}{cookieNameVisit}", $"{prefix}{cookieNameVisitor}" };
        }
        //
        private static PageCacheStoreFacts getStoreFacts(CoreController core, PageCacheRequestState state, string html) {
            int renderedPageId = core.doc.pageController.page?.id ?? 0;
            var addonSafe = new Dictionary<int, bool>();
            var addonCache = core.cacheRuntime.addonCache;
            foreach (int addonId in core.doc.pageCacheAddonIds) {
                AddonModel addon = addonCache?.create(addonId);
                // -- flagging rule (F2): OnNewVisit and auth-event addons must never be flagged pageCacheSafe, the detectors are not armed when they run (see PageCacheStoreFacts.addonPageCacheSafe)
                if (addon != null) { addonSafe[addonId] = addon.pageCacheSafe; }
            }
            var pageChain = new List<PageCachePageFacts>();
            foreach (PageContentModel page in core.doc.pageController.pageToRootList ?? new List<PageContentModel>()) {
                if (page == null) { continue; }
                pageChain.Add(new PageCachePageFacts {
                    id = page.id,
                    blockContent = page.blockContent,
                    blockPage = page.blockPage,
                    blockPageCache = page.blockPageCache,
                    triggerConditionId = page.triggerConditionId,
                    triggerSendSystemEmailId = page.triggerSendSystemEmailId,
                    triggerAddGroupId = page.triggerAddGroupId,
                    triggerRemoveGroupId = page.triggerRemoveGroupId,
                    allowHitNotification = page.allowHitNotification,
                    contactMemberId = page.contactMemberId
                });
            }
            return new PageCacheStoreFacts {
                requestDecision = state.requestDecision,
                responseStatus = core.webServer.httpContext?.Response?.status ?? "",
                redirectUrl = core.webServer.httpContext?.Response?.redirectUrl ?? "",
                contentType = core.webServer.responseContentType,
                html = html,
                maxKb = core.siteProperties.getInteger(spPageCacheMaxKb, PageCachePolicy.defaultMaxKb),
                executedAddonIds = new List<int>(core.doc.pageCacheAddonIds),
                addonPageCacheSafe = addonSafe,
                canonicalRoute = core.doc.pageCacheCanonicalRoute && renderedPageId != 0 && renderedPageId == core.doc.pageCacheCanonicalPageId,
                requestPathPage = core.webServer.requestPathPage,
                renderedPageId = renderedPageId,
                domainRootPageId = core.domain?.rootPageId ?? 0,
                domainName = core.domain?.name ?? "",
                requestHost = core.webServer.requestDomain,
                requestSecure = core.webServer.requestSecure,
                requestPort = core.webServer.requestPort,
                blockReason = core.doc.pageCacheBlockReason,
                errorCount = core.doc.pageCacheErrorCount,
                redirectCalled = core.doc.pageCacheRedirectCalled,
                userErrorCount = core.doc.userErrorList?.Count ?? 0,
                pageChain = pageChain
            };
        }
    }
}
