using System;
using System.Collections.Generic;
using System.Text;
//
namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// Site property "Page Cache Mode". Off is the default and any unknown value is off.
    /// </summary>
    internal enum PageCacheMode {
        off = 0,
        observe = 1,
        on = 2
    }
    //
    //====================================================================================================
    /// <summary>
    /// Request facts used by the anonymous page cache eligibility rule. Filled by the caller from core
    /// (webServer, domain, siteProperties, routeMap). Plain values only, so the policy stays pure.
    /// </summary>
    internal sealed class PageCacheRequestFacts {
        /// <summary>site property Page Cache Mode</summary>
        public PageCacheMode mode { get; set; } = PageCacheMode.off;
        /// <summary>site property anonymousUserResponseID; non-zero means site-wide anonymous blocking</summary>
        public int anonymousUserResponseId { get; set; }
        /// <summary>true when the staging gate passphrase is set</summary>
        public bool stagingGateActive { get; set; }
        /// <summary>core.domain.name of the domain record the request was mapped to ("*" for the wildcard domain)</summary>
        public string domainName { get; set; } = "";
        /// <summary>core.webServer.requestMethod (REQUEST_METHOD server variable, upper case)</summary>
        public string requestMethod { get; set; } = "";
        /// <summary>number of form fields</summary>
        public int formCount { get; set; }
        /// <summary>number of uploaded files</summary>
        public int fileCount { get; set; }
        /// <summary>true if the request has an Authorization header</summary>
        public bool hasAuthorizationHeader { get; set; }
        /// <summary>executeRoute routeOverride argument</summary>
        public string routeOverride { get; set; } = "";
        /// <summary>the remotemethodaddon argument from doc properties (can come from a header)</summary>
        public string remoteMethodAddonArgument { get; set; } = "";
        /// <summary>names of the query string segments, from the raw query (parseRawQueryKeys). An empty name is a segment without a name and makes the request not eligible (S4 M1)</summary>
        public IEnumerable<string> queryKeys { get; set; } = Array.Empty<string>();
        /// <summary>true when the raw request url contains a '#' (F2 / S4b: an encoded %23 in the path is cut at '#' for the cache key but stays in cp.Request.Page, Path and Link on WebApi). See hasUrlFragment</summary>
        public bool rawUrlHasFragment { get; set; }
        /// <summary>site property Page Cache Ignore Query Keys (comma list). Keys in this list do not make a request ineligible, but a request carrying them is never stored</summary>
        public string ignoreQueryKeys { get; set; } = "";
        /// <summary>names of the request cookies</summary>
        public IEnumerable<string> cookieNames { get; set; } = Array.Empty<string>();
        /// <summary>the session cookie names (visit and visitor, with the cookie prefix)</summary>
        public IEnumerable<string> sessionCookieNames { get; set; } = Array.Empty<string>();
        /// <summary>site property Page Cache Ignore Cookies (comma list of case-sensitive name prefixes)</summary>
        public string ignoreCookiePrefixes { get; set; } = "";
        /// <summary>true if the request path is the admin route</summary>
        public bool isAdminRoute { get; set; }
        /// <summary>true if the route dictionary resolves the path to a remote method or link forward</summary>
        public bool isRemoteMethodOrLinkForwardRoute { get; set; }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Request eligibility result. eligible means the request may be served from the cache (a lookup is allowed).
    /// storeAllowed means a miss may also be stored; it is false when the request carried allowlisted query keys (M3).
    /// </summary>
    internal sealed class PageCacheRequestDecision {
        public bool eligible { get; set; }
        public bool storeAllowed { get; set; }
        /// <summary>the first reason the request is not eligible, or the reason store is refused. Empty when eligible and store is allowed</summary>
        public string reason { get; set; } = "";
    }
    //
    //====================================================================================================
    /// <summary>
    /// One page in the chain from the rendered page up to the root, for the store rule.
    /// </summary>
    internal sealed class PageCachePageFacts {
        public int id { get; set; }
        public bool blockContent { get; set; }
        public bool blockPage { get; set; }
        public bool blockPageCache { get; set; }
        public int triggerConditionId { get; set; }
        /// <summary>F3: trigger action, system email to send (0 none)</summary>
        public int triggerSendSystemEmailId { get; set; }
        /// <summary>F3: trigger action, group to add the visitor to (0 none)</summary>
        public int triggerAddGroupId { get; set; }
        /// <summary>F3: trigger action, group to remove the visitor from (0 none)</summary>
        public int triggerRemoveGroupId { get; set; }
        public bool allowHitNotification { get; set; }
        public int contactMemberId { get; set; }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Facts collected after the render, for the store rule (design 6.2.2 plus S0 C1 and C3).
    /// </summary>
    internal sealed class PageCacheStoreFacts {
        /// <summary>the request decision made at lookup</summary>
        public PageCacheRequestDecision requestDecision { get; set; }
        /// <summary>response status, e.g. "200 OK"</summary>
        public string responseStatus { get; set; } = "";
        /// <summary>response redirect url</summary>
        public string redirectUrl { get; set; } = "";
        /// <summary>response content type</summary>
        public string contentType { get; set; } = "";
        /// <summary>the rendered document</summary>
        public string html { get; set; } = "";
        /// <summary>site property Page Cache Max Kb</summary>
        public int maxKb { get; set; } = PageCachePolicy.defaultMaxKb;
        /// <summary>every addon id executed while the cache was armed (S0 C1: every execute, including repeats and dependencies)</summary>
        public IEnumerable<int> executedAddonIds { get; set; } = Array.Empty<int>();
        /// <summary>
        /// pageCacheSafe of each known addon id (from the addon cache). An id that is missing is unsafe (inactive or deleted).
        /// FLAGGING RULE (F2 / S4b): never flag an OnNewVisit addon or an auth-event addon as pageCacheSafe. They run before the lookup, when the
        /// detectors (cp.Request, cp.Doc, cookie and header readers) are not armed yet, so nothing would notice them reading or writing per-visitor data.
        /// </summary>
        public IDictionary<int, bool> addonPageCacheSafe { get; set; } = new Dictionary<int, bool>();
        /// <summary>core.doc.pageCacheCanonicalRoute: the request path is the exact link alias of the rendered page</summary>
        public bool canonicalRoute { get; set; }
        /// <summary>the request path (core.webServer.requestPathPage), exact case</summary>
        public string requestPathPage { get; set; } = "";
        /// <summary>the id of the rendered page</summary>
        public int renderedPageId { get; set; }
        /// <summary>core.domain.rootPageId</summary>
        public int domainRootPageId { get; set; }
        /// <summary>core.domain.name</summary>
        public string domainName { get; set; } = "";
        /// <summary>the request host as received (core.webServer.requestDomain), not normalized</summary>
        public string requestHost { get; set; } = "";
        /// <summary>true for https</summary>
        public bool requestSecure { get; set; }
        /// <summary>the request port (0 when unknown)</summary>
        public int requestPort { get; set; }
        /// <summary>core.doc.pageCacheBlockReason (detectors, cp.Doc.BlockPageCache, csrf, cookie set)</summary>
        public string blockReason { get; set; } = "";
        /// <summary>core.doc.pageCacheErrorCount</summary>
        public int errorCount { get; set; }
        /// <summary>core.doc.pageCacheRedirectCalled</summary>
        public bool redirectCalled { get; set; }
        /// <summary>core.doc.userErrorList.Count after the render (S4 m5): a user error is per-request output</summary>
        public int userErrorCount { get; set; }
        /// <summary>the rendered page and its ancestors</summary>
        public IEnumerable<PageCachePageFacts> pageChain { get; set; } = Array.Empty<PageCachePageFacts>();
    }
    //
    //====================================================================================================
    /// <summary>
    /// Store rule result. All failing conditions are listed (for observe mode), plus the executed addon ids that are not cache-safe.
    /// </summary>
    internal sealed class PageCacheStoreDecision {
        public bool store { get; set; }
        public List<string> reasons { get; } = new List<string>();
        public List<int> unflaggedAddonIds { get; } = new List<int>();
    }
    //
    //====================================================================================================
    /// <summary>
    /// Pure decision rules for the anonymous page cache (design 6.2, 6.3; S0 corrections C1, C3).
    /// No database or core access here so it can be unit tested. Default-deny: any missing or unknown input means
    /// not eligible or not stored. This file is also compiled into ProcessorTests (linked source) because Processor is strong-named.
    /// </summary>
    internal static class PageCachePolicy {
        //
        /// <summary>default for site property Page Cache Ignore Query Keys</summary>
        internal const string defaultIgnoreQueryKeys = "utm_source,utm_medium,utm_campaign,utm_term,utm_content,gclid,fbclid,msclkid";
        /// <summary>suggested default for site property Page Cache Ignore Cookies (D9: the final list comes from observe mode)</summary>
        internal const string defaultIgnoreCookiePrefixes = "_ga,_gid,_gcl_,_fbp,_clck,_clsk,ASP.NET_SessionId";
        /// <summary>default for site property Page Cache Seconds (D6)</summary>
        internal const int defaultTtlSeconds = 300;
        /// <summary>default for site property Page Cache Max Kb</summary>
        internal const int defaultMaxKb = 512;
        /// <summary>the name of the wildcard domain</summary>
        internal const string wildcardDomainName = "*";
        //
        //====================================================================================================
        /// <summary>
        /// Parse the site property Page Cache Mode. Anything other than "observe" or "on" (case-insensitive) is off.
        /// </summary>
        internal static PageCacheMode parseMode(string value) {
            string mode = (value ?? "").Trim();
            if (mode.Equals("on", StringComparison.OrdinalIgnoreCase)) { return PageCacheMode.on; }
            if (mode.Equals("observe", StringComparison.OrdinalIgnoreCase)) { return PageCacheMode.observe; }
            return PageCacheMode.off;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Split a comma list into trimmed, non-empty entries.
        /// </summary>
        internal static List<string> splitList(string commaList) {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(commaList)) { return result; }
            foreach (string item in commaList.Split(',')) {
                string trimmed = item.Trim();
                if (trimmed.Length > 0) { result.Add(trimmed); }
            }
            return result;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Request eligibility (design 6.2 Site and Request). Session and doc conditions are separate (isSessionEligible, isDocEligible).
        /// </summary>
        internal static PageCacheRequestDecision getRequestDecision(PageCacheRequestFacts facts) {
            if (facts == null) { return notEligible("no request facts"); }
            if (facts.mode == PageCacheMode.off) { return notEligible("page cache mode off"); }
            if (facts.anonymousUserResponseId != 0) { return notEligible("site-wide anonymous blocking"); }
            if (facts.stagingGateActive) { return notEligible("staging gate active"); }
            if (string.IsNullOrWhiteSpace(facts.domainName) || facts.domainName.Equals(wildcardDomainName, StringComparison.Ordinal)) { return notEligible("wildcard or unknown domain"); }
            if (!"GET".Equals(facts.requestMethod, StringComparison.Ordinal)) { return notEligible($"request method [{sanitizeForLog(facts.requestMethod)}] is not GET"); }
            if (facts.formCount > 0) { return notEligible("form fields present"); }
            if (facts.fileCount > 0) { return notEligible("uploaded files present"); }
            if (facts.hasAuthorizationHeader) { return notEligible("authorization header present"); }
            if (!string.IsNullOrEmpty(facts.routeOverride)) { return notEligible("route override set"); }
            if (!string.IsNullOrEmpty(facts.remoteMethodAddonArgument)) { return notEligible("remotemethodaddon argument set"); }
            if (facts.isAdminRoute) { return notEligible("admin route"); }
            if (facts.isRemoteMethodOrLinkForwardRoute) { return notEligible("remote method or link forward route"); }
            //
            // -- F2: a '#' in the raw url (WebApi builds RawUrl from the decoded path, so an encoded %23 arrives as '#')
            if (facts.rawUrlHasFragment) { return notEligible("fragment in request path"); }
            //
            // -- cookies: every cookie must be a session cookie or match an allowlisted prefix (B3)
            var sessionCookies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in facts.sessionCookieNames ?? Array.Empty<string>()) {
                if (!string.IsNullOrEmpty(name)) { sessionCookies.Add(name); }
            }
            List<string> cookiePrefixes = splitList(facts.ignoreCookiePrefixes);
            foreach (string cookieName in facts.cookieNames ?? Array.Empty<string>()) {
                if (string.IsNullOrEmpty(cookieName)) { continue; }
                if (sessionCookies.Contains(cookieName)) { continue; }
                if (isOtherAppSessionCookie(cookieName)) { continue; }
                if (matchesAnyPrefix(cookieName, cookiePrefixes)) { continue; }
                return notEligible($"request cookie [{sanitizeForLog(cookieName)}] not allowed");
            }
            //
            // -- query: only allowlisted keys; allowlisted keys allow a serve but refuse a store (M3)
            var ignoreQueryKeys = new HashSet<string>(splitList(facts.ignoreQueryKeys), StringComparer.OrdinalIgnoreCase);
            bool allowlistedQueryKeyPresent = false;
            foreach (string key in facts.queryKeys ?? Array.Empty<string>()) {
                //
                // -- S4 M1: a segment without a name (/about?junk, /about?=x, a=1&&b=2) is dropped by the host's query parser but stays in the raw url that addons can print
                if (string.IsNullOrEmpty(key)) { return notEligible("query segment without a name"); }
                if (ignoreQueryKeys.Contains(key)) {
                    allowlistedQueryKeyPresent = true;
                    continue;
                }
                return notEligible($"query key [{sanitizeForLog(key)}] not allowed");
            }
            if (allowlistedQueryKeyPresent) {
                return new PageCacheRequestDecision { eligible = true, storeAllowed = false, reason = "allowlisted query key present" };
            }
            return new PageCacheRequestDecision { eligible = true, storeAllowed = true, reason = "" };
        }
        //
        //====================================================================================================
        /// <summary>
        /// default length cap of visitor-supplied text (cookie names, query keys, header names, host, path, method) in reasons and logs
        /// </summary>
        internal const int logTextMaxLength = 64;
        //
        /// <summary>
        /// S4 m6: make text safe for a log line. Removes control characters (CR, LF, tab, other C0 and C1 characters) and the Unicode line and
        /// paragraph separators and the bidi override and isolate characters (U+202A-202E, U+2066-2069), then caps the length: longer text is cut to maxLength - 3 characters plus "...". Null is empty.
        /// </summary>
        internal static string sanitizeForLog(string value, int maxLength) {
            if (string.IsNullOrEmpty(value)) { return ""; }
            var result = new StringBuilder(Math.Min(value.Length, Math.Max(0, maxLength) + 1));
            foreach (char c in value) {
                if (char.IsControl(c) || c == '\u2028' || c == '\u2029' || (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069')) { continue; }
                result.Append(c);
                if (result.Length > maxLength) { break; }
            }
            if (result.Length <= maxLength) { return result.ToString(); }
            if (maxLength <= 3) { return result.ToString(0, Math.Max(0, maxLength)); }
            return $"{result.ToString(0, maxLength - 3)}...";
        }
        //
        /// <summary>
        /// sanitizeForLog with the default cap (logTextMaxLength)
        /// </summary>
        internal static string sanitizeForLog(string value) => sanitizeForLog(value, logTextMaxLength);
        //
        //====================================================================================================
        /// <summary>
        /// S0 C8: Redis is configured but not usable for this request: not initialized (connect failed, back-off, or the shared connection was
        /// reconnecting when the cache was created), or the connection is known and not connected. Each server would then serve and bump
        /// from its own memory tier, so the page cache is skipped. connectionIsConnected is null when there is no connection object.
        /// </summary>
        internal static bool isRemoteCacheUnavailable(bool enableRemoteCache, bool remoteCacheInitialized, bool? connectionIsConnected) {
            if (!enableRemoteCache) { return false; }
            if (!remoteCacheInitialized) { return true; }
            return connectionIsConnected == false;
        }
        //
        //====================================================================================================
        /// <summary>
        /// S4 m4 (design D8, extended to the file tier in F2): mode on is refused when a local tier (memory or file) sits in front of Redis. On a
        /// Redis read error, miss or eviction the local tier can return a stale epoch on one server (CacheController falls back to the file tier), so that server would serve pages another server already invalidated.
        /// </summary>
        internal static bool isLocalTierInFrontOfRemoteCache(bool enableRemoteCache, bool enableLocalMemoryCache, bool enableLocalFileCache) {
            return enableRemoteCache && (enableLocalMemoryCache || enableLocalFileCache);
        }
        //
        /// <summary>
        /// F2 / S4b: true when the raw url contains '#'. Pure seam for the fragment rule in getRequestDecision.
        /// </summary>
        internal static bool hasUrlFragment(string rawUrl) {
            return !string.IsNullOrEmpty(rawUrl) && rawUrl.IndexOf('#') >= 0;
        }
        //
        //====================================================================================================
        /// <summary>
        /// S4 M1: the query segment names from the raw url (everything after the first '?'), url-decoded, in order, repeats kept.
        /// A segment without a name gives an empty entry: "junk" (no '='), "=x", and the empty segments of "?", "a=1&amp;&amp;b=2" and "a=1&amp;".
        /// No '?' gives an empty list. Hosts drop nameless segments from the parsed query string, so eligibility must use this list.
        /// </summary>
        internal static List<string> parseRawQueryKeys(string rawUrl) {
            var result = new List<string>();
            if (string.IsNullOrEmpty(rawUrl)) { return result; }
            int queryStart = rawUrl.IndexOf('?');
            if (queryStart < 0) { return result; }
            string query = rawUrl.Substring(queryStart + 1);
            int fragmentStart = query.IndexOf('#');
            if (fragmentStart >= 0) { query = query.Substring(0, fragmentStart); }
            foreach (string segment in query.Split('&')) {
                int equalsAt = segment.IndexOf('=');
                if (equalsAt < 0) {
                    //
                    // -- "junk" has no name, only a value-less token. Treated as a nameless segment
                    result.Add("");
                    continue;
                }
                result.Add(decodeQueryName(segment.Substring(0, equalsAt)));
            }
            return result;
        }
        //
        private static string decodeQueryName(string name) {
            try {
                return Uri.UnescapeDataString(name.Replace('+', ' '));
            } catch (Exception) {
                return name;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Session eligibility (design 6.2 Session): not authenticated, a Bot or Guest person that is not admin or developer, and not debugging.
        /// </summary>
        internal static bool isSessionEligible(bool isAuthenticated, int personTypeId, bool isAdmin, bool isDeveloper, bool visitPropertyAllowDebugging) {
            if (isAuthenticated) { return false; }
            if (visitPropertyAllowDebugging) { return false; }
            return SessionFingerprintPolicy.isGuestOrBotPerson(personTypeId, isAdmin, isDeveloper);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Doc eligibility (design 6.2 Doc): processing continues, no redirect was set during session or OnNewVisit, and no user errors.
        /// </summary>
        internal static bool isDocEligible(bool continueProcessing, string redirectUrl, int userErrorCount) {
            if (!continueProcessing) { return false; }
            if (!string.IsNullOrEmpty(redirectUrl)) { return false; }
            return userErrorCount == 0;
        }
        //
        //====================================================================================================
        /// <summary>
        /// F3: true when the page trigger does something a cached hit would skip (send a system email, add or remove a group).
        /// The Page Content field TriggerConditionID defaults to 1 (Always), so nearly every page has a condition; a condition
        /// without an action only writes a visit property and never changes the html, so it does not block storing.
        /// </summary>
        internal static bool hasTriggerAction(PageCachePageFacts page) {
            if (page == null || page.triggerConditionId == 0) { return false; }
            return page.triggerSendSystemEmailId != 0 || page.triggerAddGroupId != 0 || page.triggerRemoveGroupId != 0;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Store rule (design 6.2.2, S0 C1 and C3). Every condition is checked so observe mode can report all reasons.
        /// </summary>
        internal static PageCacheStoreDecision getStoreDecision(PageCacheStoreFacts facts) {
            var result = new PageCacheStoreDecision();
            if (facts == null) {
                result.reasons.Add("no store facts");
                return result;
            }
            //
            // -- request
            if (facts.requestDecision == null || !facts.requestDecision.eligible) {
                result.reasons.Add("request not eligible");
            } else if (!facts.requestDecision.storeAllowed) {
                result.reasons.Add(string.IsNullOrEmpty(facts.requestDecision.reason) ? "store not allowed for this request" : facts.requestDecision.reason);
            }
            //
            // -- response
            if (!isStatusOk(facts.responseStatus)) { result.reasons.Add($"response status [{facts.responseStatus}] is not 200"); }
            if (!string.IsNullOrEmpty(facts.redirectUrl)) { result.reasons.Add("redirect url set"); }
            if (!isHtmlContentType(facts.contentType)) { result.reasons.Add($"content type [{sanitizeForLog(facts.contentType)}] is not text/html"); }
            if (facts.redirectCalled) { result.reasons.Add("redirect called"); }
            if (facts.errorCount > 0) { result.reasons.Add($"errors during render [{facts.errorCount}]"); }
            if (facts.userErrorCount != 0) { result.reasons.Add($"user errors [{facts.userErrorCount}]"); }
            if (!string.IsNullOrEmpty(facts.blockReason)) { result.reasons.Add(facts.blockReason); }
            //
            // -- body sanity and size
            string html = facts.html ?? "";
            if (html.Length == 0) {
                result.reasons.Add("empty body");
            } else {
                if (html.IndexOf("</body>", StringComparison.OrdinalIgnoreCase) < 0) { result.reasons.Add("no </body> in document"); }
                long maxBytes = (long)Math.Max(0, facts.maxKb) * 1024;
                if (Encoding.UTF8.GetByteCount(html) > maxBytes) { result.reasons.Add($"document larger than [{facts.maxKb}] Kb"); }
            }
            //
            // -- host and port (C3): the stored html carries the request host and port in absolute links, so store only the canonical form
            if (string.IsNullOrEmpty(facts.domainName) || facts.domainName.Equals(wildcardDomainName, StringComparison.Ordinal)) {
                result.reasons.Add("wildcard or unknown domain");
            } else if (!string.Equals(facts.requestHost, facts.domainName, StringComparison.Ordinal)) {
                result.reasons.Add($"request host [{sanitizeForLog(facts.requestHost)}] is not exactly the domain name [{sanitizeForLog(facts.domainName)}]");
            }
            if (!isDefaultPort(facts.requestSecure, facts.requestPort)) { result.reasons.Add($"request port [{facts.requestPort}] is not the default for the scheme"); }
            //
            // -- canonical path (M2)
            bool isLandingRoot = "/".Equals(facts.requestPathPage, StringComparison.Ordinal) && facts.renderedPageId != 0 && facts.renderedPageId == facts.domainRootPageId;
            if (!facts.canonicalRoute && !isLandingRoot) { result.reasons.Add($"request path [{sanitizeForLog(facts.requestPathPage)}] is not the canonical path of the page"); }
            //
            // -- page chain
            bool hasPage = false;
            foreach (PageCachePageFacts page in facts.pageChain ?? Array.Empty<PageCachePageFacts>()) {
                if (page == null) { continue; }
                hasPage = true;
                if (page.blockContent || page.blockPage) { result.reasons.Add($"page [{page.id}] content blocking"); }
                if (page.blockPageCache) { result.reasons.Add($"page [{page.id}] block page cache"); }
                if (hasTriggerAction(page)) { result.reasons.Add($"page [{page.id}] has a trigger"); }
                if (page.allowHitNotification && page.contactMemberId != 0) { result.reasons.Add($"page [{page.id}] hit notification"); }
            }
            if (!hasPage) { result.reasons.Add("no rendered page"); }
            //
            // -- addon allowlist (default-deny, C1: every executed id, unknown ids are unsafe)
            var seen = new HashSet<int>();
            foreach (int addonId in facts.executedAddonIds ?? Array.Empty<int>()) {
                if (!seen.Add(addonId)) { continue; }
                bool safe = false;
                if (facts.addonPageCacheSafe != null && facts.addonPageCacheSafe.TryGetValue(addonId, out bool flag)) { safe = flag; }
                if (!safe) { result.unflaggedAddonIds.Add(addonId); }
            }
            if (result.unflaggedAddonIds.Count > 0) { result.reasons.Add($"addons not page cache safe [{string.Join(",", result.unflaggedAddonIds)}]"); }
            //
            result.store = result.reasons.Count == 0;
            return result;
        }
        //
        //====================================================================================================
        /// <summary>
        /// The cache key, passed as a bare name to the cache (the cache adds the app prefix). Host is lower case, the path keeps its case.
        /// Format: pagecache/v1/{scheme}/{host}/{path}/m{0|1}
        /// </summary>
        internal static string getCacheKey(bool requestSecure, string requestHost, string requestPathPage, bool isMobile) {
            string scheme = requestSecure ? "https" : "http";
            string host = (requestHost ?? "").ToLowerInvariant();
            string path = string.IsNullOrEmpty(requestPathPage) ? "/" : requestPathPage;
            return $"pagecache/v1/{scheme}/{host}/{path}/m{(isMobile ? 1 : 0)}";
        }
        //
        //====================================================================================================
        /// <summary>
        /// The bare cache key of the epoch value (a GUID string).
        /// </summary>
        internal const string epochCacheKey = "pagecache/epoch";
        //
        //====================================================================================================
        /// <summary>
        /// true if the port is the default for the scheme (80 for http, 443 for https). 0 (unknown) is not default (fail closed).
        /// </summary>
        internal static bool isDefaultPort(bool requestSecure, int port) {
            return requestSecure ? port == 443 : port == 80;
        }
        //
        //====================================================================================================
        /// <summary>
        /// true if the status is 200 ("200" or "200 OK")
        /// </summary>
        internal static bool isStatusOk(string status) {
            string value = (status ?? "").Trim();
            if (value.Equals("200", StringComparison.Ordinal)) { return true; }
            return value.StartsWith("200 ", StringComparison.Ordinal);
        }
        //
        //====================================================================================================
        /// <summary>
        /// true if the content type is text/html, with or without parameters
        /// </summary>
        internal static bool isHtmlContentType(string contentType) {
            string value = (contentType ?? "").Trim();
            if (value.Equals("text/html", StringComparison.OrdinalIgnoreCase)) { return true; }
            return value.StartsWith("text/html;", StringComparison.OrdinalIgnoreCase);
        }
        //
        //====================================================================================================
        //
        /// <summary>
        /// Contensive session cookie suffixes (Constants.cookieNameVisit, Constants.cookieNameVisitor). Other Contensive apps on the same
        /// parent domain send their own "{app}visit" and "{app}visitor" cookies. This app never reads them: core reads only its own
        /// session cookies by exact name, and an addon read of any cookie trips the cp.Request.Cookie detector at render, so they
        /// cannot change this app's output and do not make a request ineligible.
        /// </summary>
        private static readonly string[] otherAppSessionCookieSuffixes = ["visit", "visitor"];
        //
        internal static bool isOtherAppSessionCookie(string cookieName) {
            if (string.IsNullOrEmpty(cookieName)) { return false; }
            foreach (string suffix in otherAppSessionCookieSuffixes) {
                if (cookieName.Length > suffix.Length && cookieName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) { return true; }
            }
            return false;
        }
        //
        private static bool matchesAnyPrefix(string name, List<string> prefixes) {
            foreach (string prefix in prefixes) {
                if (name.StartsWith(prefix, StringComparison.Ordinal)) { return true; }
            }
            return false;
        }
        //
        private static PageCacheRequestDecision notEligible(string reason) {
            return new PageCacheRequestDecision { eligible = false, storeAllowed = false, reason = reason };
        }
    }
}
