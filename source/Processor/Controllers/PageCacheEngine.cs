using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Newtonsoft.Json;
//
namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// One response header stored with a page cache entry. Immutable.
    /// </summary>
    internal sealed class PageCacheHeader {
        [JsonConstructor]
        public PageCacheHeader(string name, string value) {
            this.name = name ?? "";
            this.value = value ?? "";
        }
        public string name { get; }
        public string value { get; }
    }
    //
    //====================================================================================================
    /// <summary>
    /// A stored page (design 6.3). Immutable (S0 C5): the local memory cache hands the same instance to concurrent requests,
    /// so nothing may ever write to an entry after it is created. Responses are built from it as new strings.
    /// The html never contains per-visit output (the cookie-test script is injected per response, step 8).
    /// It is stored in the cache as a JSON string, so every read also gets its own copy.
    /// </summary>
    internal sealed class PageCacheEntry {
        [JsonConstructor]
        public PageCacheEntry(string html, string contentType, IList<PageCacheHeader> headers, int pageId, string pageTitle, string epoch, DateTime savedUtc) {
            this.html = html ?? "";
            this.contentType = contentType ?? "";
            var headerCopy = new List<PageCacheHeader>();
            if (headers != null) {
                foreach (PageCacheHeader header in headers) {
                    if (header != null) { headerCopy.Add(header); }
                }
            }
            this.headers = new ReadOnlyCollection<PageCacheHeader>(headerCopy);
            this.pageId = pageId;
            this.pageTitle = pageTitle ?? "";
            this.epoch = epoch ?? "";
            this.savedUtc = DateTime.SpecifyKind(savedUtc, DateTimeKind.Utc);
        }
        /// <summary>the clean document as rendered, without the per-visit cookie test</summary>
        public string html { get; }
        public string contentType { get; }
        /// <summary>the response headers added during the render, after the lookup snapshot (S0 C13). Never Set-Cookie or Location</summary>
        public IReadOnlyList<PageCacheHeader> headers { get; }
        /// <summary>the rendered page id, for the viewing record on a hit</summary>
        public int pageId { get; }
        /// <summary>the first page title, for the viewing record on a hit</summary>
        public string pageTitle { get; }
        /// <summary>the epoch value read at lookup (not at store), so a render that straddles an epoch bump misses later (M4)</summary>
        public string epoch { get; }
        public DateTime savedUtc { get; }
    }
    //
    //====================================================================================================
    /// <summary>
    /// The cache operations the page cache needs. Core implements it over CacheController (bare key names: the cache adds the app prefix).
    /// Tests implement it in memory, including a store that throws.
    /// </summary>
    internal interface IPageCacheStore {
        /// <summary>read a text value; empty on a miss. May throw.</summary>
        string read(string key);
        /// <summary>write a text value with no dependencies. May throw.</summary>
        void write(string key, string value, DateTime invalidationDate);
    }
    //
    //====================================================================================================
    /// <summary>
    /// Result of a lookup. On a miss, epoch is the value read (or created) at lookup, to be saved in the entry if the render is stored.
    /// </summary>
    internal sealed class PageCacheLookupResult {
        public bool hit { get; set; }
        public PageCacheEntry entry { get; set; }
        /// <summary>the epoch read at lookup. Empty if it could not be read or created (then the render must not be stored)</summary>
        public string epoch { get; set; } = "";
        /// <summary>why the lookup missed (for logging and observe data)</summary>
        public string reason { get; set; } = "";
        /// <summary>true if an exception happened. A lookup that failed must not store (M5)</summary>
        public bool failed { get; set; }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Per-request page cache state between lookup and store, kept on core.doc.
    /// </summary>
    internal sealed class PageCacheRequestState {
        public PageCacheMode mode { get; set; } = PageCacheMode.off;
        public string key { get; set; } = "";
        public string epoch { get; set; } = "";
        public bool lookupFailed { get; set; }
        public PageCacheRequestDecision requestDecision { get; set; }
        /// <summary>number of response headers at lookup (S0 C13). Only headers added after it are stored</summary>
        public int responseHeaderStartCount { get; set; }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Pure page cache mechanics (design 6.3, 6.4, 6.6; S0 C5, C11, C13, C15): epoch, lookup, store, response building and the
    /// epoch-bump rule. No core access, so it can be unit tested. This file is also compiled into ProcessorTests (linked source).
    /// Every method that touches the store catches all exceptions: an exception is a miss and no store (M5).
    /// </summary>
    internal static class PageCacheEngine {
        //
        /// <summary>how long the epoch value is kept. Entries expire long before; an evicted epoch only causes misses</summary>
        internal const int epochDays = 365;
        //
        //====================================================================================================
        /// <summary>
        /// Read the epoch value. If empty (never set, evicted, or cleared by invalidateAll), store a new GUID and return it.
        /// Returns empty on any exception.
        /// </summary>
        internal static string readOrCreateEpoch(IPageCacheStore store, DateTime invalidationBase, out bool created) {
            created = false;
            try {
                string epoch = store.read(PageCachePolicy.epochCacheKey) ?? "";
                if (!string.IsNullOrEmpty(epoch)) { return epoch; }
                epoch = newEpoch();
                store.write(PageCachePolicy.epochCacheKey, epoch, invalidationBase.AddDays(epochDays));
                created = true;
                return epoch;
            } catch (Exception) {
                return "";
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Bump the epoch: store a new GUID. Every entry saved with an older epoch misses from now on. Clock independent (S0 C6).
        /// Returns false on any exception.
        /// </summary>
        internal static bool bumpEpoch(IPageCacheStore store, DateTime invalidationBase) {
            try {
                store.write(PageCachePolicy.epochCacheKey, newEpoch(), invalidationBase.AddDays(epochDays));
                return true;
            } catch (Exception) {
                return false;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Lookup (design 6.3 read checks): the epoch is read first and returned for a later store; then the entry must exist,
        /// carry the current non-empty epoch, be younger than the TTL by its own savedUtc (the cache does not check TTL on read),
        /// and have a non-empty body. Any failure or exception is a miss.
        /// </summary>
        internal static PageCacheLookupResult lookup(IPageCacheStore store, string key, DateTime nowUtc, DateTime invalidationBase, int ttlSeconds) {
            var result = new PageCacheLookupResult();
            try {
                if (store == null || string.IsNullOrEmpty(key)) {
                    result.reason = "no store or key";
                    result.failed = true;
                    return result;
                }
                result.epoch = readOrCreateEpoch(store, invalidationBase, out bool created);
                if (string.IsNullOrEmpty(result.epoch)) {
                    result.reason = "epoch could not be read";
                    result.failed = true;
                    return result;
                }
                if (created) {
                    result.reason = "new epoch";
                    return result;
                }
                string json = store.read(key) ?? "";
                if (string.IsNullOrEmpty(json)) {
                    result.reason = "no entry";
                    return result;
                }
                PageCacheEntry entry = deserializeEntry(json);
                if (entry == null) {
                    result.reason = "entry could not be read";
                    return result;
                }
                if (!string.Equals(entry.epoch, result.epoch, StringComparison.Ordinal)) {
                    result.reason = "entry epoch is not current";
                    return result;
                }
                if (entry.savedUtc.AddSeconds(Math.Max(0, ttlSeconds)) <= DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)) {
                    result.reason = "entry older than ttl";
                    return result;
                }
                if (string.IsNullOrEmpty(entry.html)) {
                    result.reason = "entry body empty";
                    return result;
                }
                result.hit = true;
                result.entry = entry;
                return result;
            } catch (Exception ex) {
                result.hit = false;
                result.entry = null;
                result.failed = true;
                result.reason = $"exception during lookup [{ex.GetType().Name}]";
                return result;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Store an entry with the TTL and no dependency keys. Returns false on any exception.
        /// </summary>
        internal static bool store(IPageCacheStore store, string key, PageCacheEntry entry, DateTime invalidationBase, int ttlSeconds) {
            try {
                if (store == null || string.IsNullOrEmpty(key) || entry == null) { return false; }
                if (string.IsNullOrEmpty(entry.epoch) || string.IsNullOrEmpty(entry.html)) { return false; }
                store.write(key, serializeEntry(entry), invalidationBase.AddSeconds(Math.Max(1, ttlSeconds)));
                return true;
            } catch (Exception) {
                return false;
            }
        }
        //
        //====================================================================================================
        //
        internal static string serializeEntry(PageCacheEntry entry) => JsonConvert.SerializeObject(entry);
        //
        internal static PageCacheEntry deserializeEntry(string json) {
            try {
                return JsonConvert.DeserializeObject<PageCacheEntry>(json);
            } catch (Exception) {
                return null;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// The response headers added after the lookup snapshot (S0 C13), without Set-Cookie (cookies are always live) and Location.
        /// </summary>
        internal static List<PageCacheHeader> getHeadersAddedSince(IList<KeyValuePair<string, string>> responseHeaders, int startCount) {
            var result = new List<PageCacheHeader>();
            if (responseHeaders == null) { return result; }
            for (int i = Math.Max(0, startCount); i < responseHeaders.Count; i++) {
                string name = responseHeaders[i].Key ?? "";
                if (name.Length == 0) { continue; }
                if (name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)) { continue; }
                if (name.Equals("Location", StringComparison.OrdinalIgnoreCase)) { continue; }
                result.Add(new PageCacheHeader(name, responseHeaders[i].Value));
            }
            return result;
        }
        //
        //====================================================================================================
        /// <summary>
        /// The self-contained cookie-test script (S0 C11): it does not rely on ready() or cj.ajax being in the stored page.
        /// When the browser has cookies, it requests the current url with the cookie-detect key, which the web server handles
        /// before any page work (WebServerController constructor).
        /// </summary>
        internal static string getCookieTestScript(string cookieDetectRequestName, string token) {
            string name = jsString(cookieDetectRequestName);
            string value = jsString(token);
            return $"<script>(function(){{function t(){{if(document.cookie){{var x=new XMLHttpRequest();x.open('GET','?{name}='+encodeURIComponent('{value}'),true);x.send();}}}}if(document.readyState!='loading'){{t();}}else{{document.addEventListener('DOMContentLoaded',t);}}}})();</script>";
        }
        //
        //====================================================================================================
        /// <summary>
        /// Insert a fragment before the last &lt;/body&gt; (case-insensitive), or append it when there is none. Returns a new string.
        /// </summary>
        internal static string injectBeforeBodyEnd(string html, string fragment) {
            string source = html ?? "";
            if (string.IsNullOrEmpty(fragment)) { return source; }
            int pos = source.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            if (pos < 0) { return $"{source}{fragment}"; }
            return $"{source.Substring(0, pos)}{fragment}{source.Substring(pos)}";
        }
        //
        //====================================================================================================
        /// <summary>
        /// true if the cookie test belongs on this response (first page of the visit, session cookies enabled)
        /// </summary>
        internal static bool allowCookieTest(bool disableSessionCookies, int visitPageVisits) {
            return !disableSessionCookies && visitPageVisits == 1;
        }
        //
        //====================================================================================================
        /// <summary>
        /// The end-of-request epoch-bump rule (design 6.4 item 1, S0 C10). Bump when an explicit bump was requested (clipboard paste),
        /// or when an authenticated admin or content manager made a non-GET request, an admin-route request or a remote-method request.
        /// isAdminOrContentManager is a function so the content-manager query only runs when everything else already holds.
        /// </summary>
        internal static bool shouldBumpEpoch(PageCacheMode mode, bool bumpRequested, bool isAuthenticated, string requestMethod, bool isAdminRoute, bool isRemoteMethodRoute, Func<bool> isAdminOrContentManager) {
            //
            // -- S4 m2: mode off never bumps, and never runs the content-manager query
            if (mode == PageCacheMode.off) { return false; }
            return shouldBumpEpoch(bumpRequested, isAuthenticated, requestMethod, isAdminRoute, isRemoteMethodRoute, isAdminOrContentManager);
        }
        //
        internal static bool shouldBumpEpoch(bool bumpRequested, bool isAuthenticated, string requestMethod, bool isAdminRoute, bool isRemoteMethodRoute, Func<bool> isAdminOrContentManager) {
            if (bumpRequested) { return true; }
            if (!isAuthenticated) { return false; }
            bool isGet = "GET".Equals(requestMethod ?? "", StringComparison.OrdinalIgnoreCase);
            if (isGet && !isAdminRoute && !isRemoteMethodRoute) { return false; }
            return isAdminOrContentManager != null && isAdminOrContentManager();
        }
        //
        //====================================================================================================
        //
        private static string newEpoch() => Guid.NewGuid().ToString();
        //
        private static string jsString(string value) {
            return (value ?? "").Replace("\\", "\\\\").Replace("'", "\\'").Replace("<", "\\x3c").Replace("\r", "").Replace("\n", "");
        }
    }
}
