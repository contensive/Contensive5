
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Net;
using System.Threading;
using Contensive.Processor;
using Contensive.Processor.Controllers;

/// <summary>
/// Lightweight pre-route security filter that catches malicious URLs which bypass
/// Contensive's route table (and therefore never trigger onPageStartEvent addons).
///
/// All state is static/in-memory for fast checks. CPClass is only instantiated
/// on the rare write path (blocking an IP or refreshing patterns from the database).
///
/// Requires the aoSecurity collection tables: aoSecurityUrlPatterns, aoIpBlockList, aoSecurityEvents.
/// Uses direct SQL (no dependency on aoSecurity addon assembly).
/// </summary>
public static class PreRouteSecurityFilter {
    //
    // -- in-memory blocked IP set: IP -> expiry (UTC)
    private static readonly ConcurrentDictionary<string, DateTime> blockedIps
        = new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
    //
    // -- in-memory patterns (volatile reference swap for thread-safe reads)
    private static volatile PatternSet patterns = new PatternSet();
    //
    // -- per-IP suspicious hit counter: IP -> (count, windowStart)
    private static readonly ConcurrentDictionary<string, SuspiciousCounter> suspiciousCounts
        = new ConcurrentDictionary<string, SuspiciousCounter>(StringComparer.OrdinalIgnoreCase);
    //
    // -- app name for CPClass instantiation on write path
    private static string appName = "";
    //
    // -- configurable thresholds (loaded at init, refreshed with patterns)
    private static int suspiciousLimit = 5;
    private static int blockMinutes = 1440;
    private static int windowSeconds = 60;
    private static bool trustForwardedFor = false;
    //
    // -- pattern refresh tracking
    private static DateTime lastPatternRefresh = DateTime.MinValue;
    private static readonly TimeSpan patternRefreshInterval = TimeSpan.FromMinutes(5);
    private static int refreshing = 0; // 0=idle, 1=refreshing (Interlocked gate)
    //
    // -- private IP prefixes to skip (same as AbuseDetectionAddon)
    private static readonly string[] privateIpPrefixes = { "127.", "10.", "192.168.", "::1", "0:0:0:0:0:0:0:1" };
    //
    // -- initialization flag
    private static bool initialized = false;
    //
    /// <summary>
    /// Whether the filter trusts X-Forwarded-For headers for client IP extraction.
    /// Only enable when the site is behind a trusted reverse proxy or CDN.
    /// Default false — use REMOTE_ADDR only.
    /// </summary>
    public static bool TrustForwardedFor => trustForwardedFor;
    //
    //====================================================================================================
    /// <summary>
    /// Initialize the filter at app start. Creates a lightweight CPClass (no session)
    /// to load patterns, blocked IPs, and config thresholds from the database.
    /// </summary>
    public static void Initialize(string applicationName) {
        appName = applicationName;
        try {
            using (var cp = new CPClass(appName)) {
                loadPatternsFromDb(cp);
                loadBlockedIpsFromDb(cp);
                loadThresholds(cp);
            }
            lastPatternRefresh = DateTime.UtcNow;
            initialized = true;
        } catch (Exception ex) {
            LogController.logShortLine($"PreRouteSecurityFilter.Initialize exception: {ex.Message}", Contensive.BaseClasses.CPLogBaseClass.LogLevel.Error);
            initialized = true; // allow requests through even if init fails
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Test seam: initialize with preloaded data, no database required.
    /// </summary>
    public static void InitializeForTesting(PatternSet testPatterns, int testSuspiciousLimit, int testBlockMinutes, int testWindowSeconds) {
        patterns = testPatterns;
        suspiciousLimit = testSuspiciousLimit;
        blockMinutes = testBlockMinutes;
        windowSeconds = testWindowSeconds;
        blockedIps.Clear();
        suspiciousCounts.Clear();
        initialized = true;
    }
    //
    //====================================================================================================
    /// <summary>
    /// Fast-path check for a request. Returns Allow or Block403.
    /// No CPClass instantiation on the common path.
    /// </summary>
    public static FilterResult Check(string ip, string requestPath, string queryString, string userAgent) {
        if (!initialized) { return FilterResult.Allow; }
        if (string.IsNullOrWhiteSpace(ip)) { return FilterResult.Allow; }
        //
        // -- skip private/localhost IPs
        foreach (var prefix in privateIpPrefixes) {
            if (ip.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || ip.Equals(prefix, StringComparison.OrdinalIgnoreCase)) {
                return FilterResult.Allow;
            }
        }
        //
        // -- check blocked IP cache
        if (blockedIps.TryGetValue(ip, out DateTime expiry)) {
            if (DateTime.UtcNow < expiry) {
                return FilterResult.Block403;
            }
            blockedIps.TryRemove(ip, out _);
        }
        //
        // -- throttled pattern refresh
        if (DateTime.UtcNow - lastPatternRefresh > patternRefreshInterval) {
            if (Interlocked.CompareExchange(ref refreshing, 1, 0) == 0) {
                try {
                    RefreshPatterns();
                } finally {
                    Interlocked.Exchange(ref refreshing, 0);
                }
            }
        }
        //
        // -- normalize for matching
        string pathLower = (requestPath ?? "").ToLowerInvariant();
        string fullUrl = $"{pathLower}?{(queryString ?? "").ToLowerInvariant()}";
        string browserLower = (userAgent ?? "").ToLowerInvariant();
        //
        // -- check patterns
        bool isSuspicious = false;
        PatternSet currentPatterns = patterns;
        //
        // -- check allowlist — allowed paths bypass all pattern checks (StartsWith)
        if (currentPatterns.allowedPathPrefixes.Count > 0) {
            foreach (var prefix in currentPatterns.allowedPathPrefixes) {
                if (pathLower.StartsWith(prefix)) {
                    return FilterResult.Allow;
                }
            }
        }
        //
        if (!isSuspicious && currentPatterns.pathPatterns.Count > 0) {
            foreach (var pattern in currentPatterns.pathPatterns) {
                if (pathLower.Contains(pattern)) {
                    isSuspicious = true;
                    break;
                }
            }
        }
        //
        if (!isSuspicious && currentPatterns.urlPatterns.Count > 0) {
            foreach (var pattern in currentPatterns.urlPatterns) {
                if (fullUrl.Contains(pattern)) {
                    isSuspicious = true;
                    break;
                }
            }
        }
        //
        if (!isSuspicious && !string.IsNullOrEmpty(browserLower) && currentPatterns.userAgentPatterns.Count > 0) {
            foreach (var pattern in currentPatterns.userAgentPatterns) {
                if (browserLower.Contains(pattern)) {
                    isSuspicious = true;
                    break;
                }
            }
        }
        //
        if (!isSuspicious) { return FilterResult.Allow; }
        //
        // -- increment suspicious counter for this IP
        DateTime now = DateTime.UtcNow;
        var counter = suspiciousCounts.AddOrUpdate(
            ip,
            new SuspiciousCounter { count = 1, windowStart = now },
            (key, existing) => {
                if ((now - existing.windowStart).TotalSeconds > windowSeconds) {
                    existing.count = 1;
                    existing.windowStart = now;
                } else {
                    existing.count++;
                }
                return existing;
            }
        );
        //
        // -- check if threshold exceeded
        if (counter.count > suspiciousLimit) {
            string reason = $"Pre-route suspicious request limit exceeded: {counter.count} suspicious requests in {windowSeconds}s (limit: {suspiciousLimit}), path: {requestPath}";
            BlockIp(ip, reason);
            return FilterResult.Block403;
        }
        //
        // -- throttled purge of expired suspicious counters (~1 in 100 checks)
        if (new Random().Next(100) == 0) {
            PurgeExpiredCounters();
        }
        //
        return FilterResult.Allow;
    }
    //
    //====================================================================================================
    /// <summary>
    /// Block an IP by writing to the database and adding to the in-memory cache.
    /// This is the rare/write path — CPClass is instantiated here.
    /// </summary>
    private static void BlockIp(string ip, string reason) {
        try {
            if (!IPAddress.TryParse(ip, out _)) {
                LogController.logShortLine($"PreRouteSecurityFilter.BlockIp skipped invalid IP [{ip}]", Contensive.BaseClasses.CPLogBaseClass.LogLevel.Warn);
                return;
            }
            DateTime expiresUtc = DateTime.UtcNow.AddMinutes(blockMinutes);
            blockedIps[ip] = expiresUtc;
            //
            // -- write to database on background thread to avoid blocking the request
            ThreadPool.QueueUserWorkItem(_ => {
                try {
                    using (var cp = new CPClass(appName)) {
                        DateTime expiresLocal = DateTime.Now.AddMinutes(blockMinutes);
                        string sqlIp = cp.Db.EncodeSQLText(ip);
                        string sqlReason = cp.Db.EncodeSQLText(reason);
                        string sqlExpires = cp.Db.EncodeSQLDate(expiresLocal);
                        string sqlNow = cp.Db.EncodeSQLDate(DateTime.Now);
                        //
                        // -- insert block record
                        cp.Db.ExecuteNonQuery(
                            $"INSERT INTO aoIpBlockList (name, ipAddress, reason, blockExpires, requestCount, autoBlocked, active, dateAdded, createdBy, modifiedBy, modifiedDate, ccGuid)"
                            + $" VALUES ({sqlIp}, {sqlIp}, {sqlReason}, {sqlExpires}, 0, 1, 1, {sqlNow}, 0, 0, {sqlNow}, '{Guid.NewGuid()}')"
                        );
                        //
                        // -- insert security event
                        cp.Db.ExecuteNonQuery(
                            $"INSERT INTO aoSecurityEvents (name, eventType, detail, ipAddress, active, dateAdded, createdBy, modifiedBy, modifiedDate, ccGuid)"
                            + $" VALUES ({sqlIp}, 'ip-auto-blocked-preroute', {sqlReason}, {sqlIp}, 1, {sqlNow}, 0, 0, {sqlNow}, '{Guid.NewGuid()}')"
                        );
                    }
                } catch (Exception ex) {
                    LogController.logShortLine($"PreRouteSecurityFilter.BlockIp db write exception: {ex.Message}", Contensive.BaseClasses.CPLogBaseClass.LogLevel.Error);
                }
            });
        } catch (Exception ex) {
            LogController.logShortLine($"PreRouteSecurityFilter.BlockIp exception: {ex.Message}", Contensive.BaseClasses.CPLogBaseClass.LogLevel.Error);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Refresh patterns, blocked IPs, and thresholds from the database.
    /// </summary>
    public static void RefreshPatterns() {
        try {
            using (var cp = new CPClass(appName)) {
                loadPatternsFromDb(cp);
                loadBlockedIpsFromDb(cp);
                loadThresholds(cp);
            }
            lastPatternRefresh = DateTime.UtcNow;
        } catch (Exception ex) {
            LogController.logShortLine($"PreRouteSecurityFilter.RefreshPatterns exception: {ex.Message}", Contensive.BaseClasses.CPLogBaseClass.LogLevel.Error);
        }
    }
    //
    //====================================================================================================
    private static void loadPatternsFromDb(CPClass cp) {
        var newPatterns = new PatternSet();
        try {
            //
            // -- load link aliases to exclude from path patterns
            var linkAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try {
                using (DataTable laDt = cp.Db.ExecuteQuery("SELECT name FROM cclinkaliases WHERE active=1")) {
                    foreach (DataRow row in laDt.Rows) {
                        string alias = (row["name"]?.ToString() ?? "").ToLowerInvariant().Trim();
                        if (!string.IsNullOrEmpty(alias)) { linkAliases.Add(alias); }
                    }
                }
            } catch (Exception) {
                // table may not exist
            }
            //
            // -- load remote method addon links to exclude from path patterns
            var remoteMethods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try {
                using (DataTable rmDt = cp.Db.ExecuteQuery("SELECT remoteAssetLink FROM ccaggregatefunctions WHERE active=1 AND remoteMethod=1 AND remoteAssetLink IS NOT NULL AND remoteAssetLink <> ''")) {
                    foreach (DataRow row in rmDt.Rows) {
                        string link = (row["remoteAssetLink"]?.ToString() ?? "").ToLowerInvariant().Trim();
                        if (!string.IsNullOrEmpty(link)) { remoteMethods.Add(link); }
                    }
                }
            } catch (Exception) {
                // table may not exist
            }
            //
            // -- load security URL patterns, excluding link-alias and remote-method matches
            using (DataTable dt = cp.Db.ExecuteQuery("SELECT pattern, matchTarget FROM aoSecurityUrlPatterns WHERE active=1")) {
                foreach (DataRow row in dt.Rows) {
                    string pattern = (row["pattern"]?.ToString() ?? "").ToLowerInvariant();
                    string matchTarget = (row["matchTarget"]?.ToString() ?? "").ToLowerInvariant();
                    if (string.IsNullOrEmpty(pattern)) { continue; }
                    //
                    // -- skip path patterns that match a link alias or remote method
                    if (matchTarget == "path" && linkAliases.Contains(pattern)) { continue; }
                    if (matchTarget == "path" && remoteMethods.Contains(pattern)) { continue; }
                    //
                    switch (matchTarget) {
                        case "allowpath":
                            newPatterns.allowedPathPrefixes.Add(pattern);
                            break;
                        case "path":
                            newPatterns.pathPatterns.Add(pattern);
                            break;
                        case "url":
                            newPatterns.urlPatterns.Add(pattern);
                            break;
                        case "user-agent":
                            newPatterns.userAgentPatterns.Add(pattern);
                            break;
                    }
                }
            }
        } catch (Exception) {
            // table may not exist if aoSecurity collection is not installed — use empty patterns
        }
        patterns = newPatterns;
    }
    //
    //====================================================================================================
    private static void loadBlockedIpsFromDb(CPClass cp) {
        try {
            string sqlNow = cp.Db.EncodeSQLDate(DateTime.Now);
            using (DataTable dt = cp.Db.ExecuteQuery($"SELECT ipAddress, blockExpires FROM aoIpBlockList WHERE active=1 AND blockExpires>{sqlNow}")) {
                foreach (DataRow row in dt.Rows) {
                    string ip = row["ipAddress"]?.ToString() ?? "";
                    if (string.IsNullOrEmpty(ip)) { continue; }
                    if (!IPAddress.TryParse(ip, out _)) { continue; }
                    DateTime expires = DateTime.TryParse(row["blockExpires"]?.ToString(), out DateTime parsed) ? parsed.ToUniversalTime() : DateTime.UtcNow;
                    blockedIps[ip] = expires;
                }
            }
        } catch (Exception) {
            // table may not exist if aoSecurity collection is not installed
        }
    }
    //
    //====================================================================================================
    private static void loadThresholds(CPClass cp) {
        try {
            suspiciousLimit = cp.Site.GetInteger("AbuseDetect_SuspiciousLimit", 5);
            blockMinutes = cp.Site.GetInteger("AbuseDetect_BlockMinutes", 1440);
            windowSeconds = cp.Site.GetInteger("AbuseDetect_WindowSeconds", 60);
            trustForwardedFor = cp.Site.GetBoolean("AbuseDetect_TrustForwardedFor", false);
        } catch (Exception) {
            // use defaults
        }
    }
    //
    //====================================================================================================
    private static void PurgeExpiredCounters() {
        DateTime now = DateTime.UtcNow;
        foreach (var kvp in suspiciousCounts) {
            if ((now - kvp.Value.windowStart).TotalSeconds > windowSeconds * 2) {
                suspiciousCounts.TryRemove(kvp.Key, out _);
            }
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Result of the pre-route security check.
    /// </summary>
    public enum FilterResult {
        /// <summary>Request is not suspicious — caller should return 404.</summary>
        Allow,
        /// <summary>Request is blocked — caller should return 403.</summary>
        Block403
    }
    //
    //====================================================================================================
    /// <summary>
    /// Holds loaded patterns grouped by match target.
    /// </summary>
    public class PatternSet {
        public List<string> pathPatterns { get; set; } = new List<string>();
        public List<string> urlPatterns { get; set; } = new List<string>();
        public List<string> userAgentPatterns { get; set; } = new List<string>();
        public List<string> allowedPathPrefixes { get; set; } = new List<string>();
    }
    //
    //====================================================================================================
    /// <summary>
    /// Tracks suspicious request count per IP within a time window.
    /// </summary>
    public class SuspiciousCounter {
        public int count;
        public DateTime windowStart;
    }
}
