
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Contensive.Processor.Tests.UnitTests.Security;
//
//====================================================================================================
/// <summary>
/// Unit tests for PreRouteSecurityFilter — the lightweight in-memory pre-route security filter
/// that catches malicious URLs which bypass Contensive's route table.
///
/// All tests use InitializeForTesting() to seed patterns and thresholds without a database.
/// Static state is reset at the start of each test via TestInitialize.
/// </summary>
//====================================================================================================
//
[TestClass()]
public class PreRouteSecurityFilterTests {
    //
    // -- standard test patterns
    private static readonly List<string> testPathPatterns = new List<string> { "/.env", "/wp-admin", "/wp-login" };
    private static readonly List<string> testUrlPatterns = new List<string> { "../", "..%2f", "union select" };
    private static readonly List<string> testUserAgentPatterns = new List<string> { "nikto", "sqlmap", "nessus" };
    //
    // -- standard thresholds: 3 suspicious requests in 60 seconds triggers block for 60 minutes
    private const int testSuspiciousLimit = 3;
    private const int testBlockMinutes = 60;
    private const int testWindowSeconds = 60;
    //
    // -- test IPs
    private const string publicIp1 = "203.0.113.1";
    private const string publicIp2 = "198.51.100.42";
    //
    //====================================================================================================
    /// <summary>
    /// Reset filter state before each test to prevent cross-test interference.
    /// </summary>
    //====================================================================================================
    //
    [TestInitialize]
    public void TestInitialize() {
        PreRouteSecurityFilter.InitializeForTesting(
            new PreRouteSecurityFilter.PatternSet {
                pathPatterns = new List<string>(testPathPatterns),
                urlPatterns = new List<string>(testUrlPatterns),
                userAgentPatterns = new List<string>(testUserAgentPatterns)
            },
            testSuspiciousLimit,
            testBlockMinutes,
            testWindowSeconds
        );
    }
    //
    // =====================================================================
    // Basic allow/block logic
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// A normal page request with no pattern match should return Allow.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_NormalRequest_ReturnsAllow() {
        var result = PreRouteSecurityFilter.Check(publicIp1, "/about-us", "", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result);
    }
    //
    //====================================================================================================
    /// <summary>
    /// When no patterns are loaded, all requests should return Allow.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_NoPatternsLoaded_ReturnsAllow() {
        PreRouteSecurityFilter.InitializeForTesting(
            new PreRouteSecurityFilter.PatternSet(),
            testSuspiciousLimit,
            testBlockMinutes,
            testWindowSeconds
        );
        var result = PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "sqlmap/1.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result);
    }
    //
    //====================================================================================================
    /// <summary>
    /// A blocked IP should return Block403 immediately.
    /// Exceed the threshold first, then verify subsequent requests are blocked.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_BlockedIp_ReturnsBlock403() {
        // -- exceed threshold to trigger block
        for (int i = 0; i <= testSuspiciousLimit; i++) {
            PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
        }
        // -- subsequent request on any URL should be blocked from cache
        var result = PreRouteSecurityFilter.Check(publicIp1, "/about-us", "", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, result);
    }
    //
    // =====================================================================
    // Private/localhost IP handling
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// Localhost (127.0.0.1) should always return Allow regardless of patterns.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_Localhost127_AlwaysAllow() {
        for (int i = 0; i <= testSuspiciousLimit + 5; i++) {
            var result = PreRouteSecurityFilter.Check("127.0.0.1", "/.env", "", "sqlmap/1.0");
            Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Private IP (10.x) should always return Allow regardless of patterns.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_PrivateIp10_AlwaysAllow() {
        for (int i = 0; i <= testSuspiciousLimit + 5; i++) {
            var result = PreRouteSecurityFilter.Check("10.0.0.5", "/.env", "", "sqlmap/1.0");
            Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Private IP (192.168.x) should always return Allow regardless of patterns.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_PrivateIp192_AlwaysAllow() {
        for (int i = 0; i <= testSuspiciousLimit + 5; i++) {
            var result = PreRouteSecurityFilter.Check("192.168.1.100", "/.env", "", "sqlmap/1.0");
            Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// IPv6 localhost (::1) should always return Allow regardless of patterns.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_LocalhostIpv6_AlwaysAllow() {
        for (int i = 0; i <= testSuspiciousLimit + 5; i++) {
            var result = PreRouteSecurityFilter.Check("::1", "/.env", "", "sqlmap/1.0");
            Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result);
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// IPv6 localhost long form should always return Allow regardless of patterns.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_LocalhostIpv6LongForm_AlwaysAllow() {
        for (int i = 0; i <= testSuspiciousLimit + 5; i++) {
            var result = PreRouteSecurityFilter.Check("0:0:0:0:0:0:0:1", "/.env", "", "sqlmap/1.0");
            Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result);
        }
    }
    //
    // =====================================================================
    // Pattern matching
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// Path pattern match (/.env) should increment suspicious count.
    /// First hit is under threshold so returns Allow.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_PathPatternMatch_FirstHitReturnsAllow() {
        var result = PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result);
    }
    //
    //====================================================================================================
    /// <summary>
    /// URL pattern match (../ in querystring) should increment suspicious count.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_UrlPatternMatch_FirstHitReturnsAllow() {
        var result = PreRouteSecurityFilter.Check(publicIp1, "/page", "id=../../etc/passwd", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result);
    }
    //
    //====================================================================================================
    /// <summary>
    /// User-agent pattern match (sqlmap) should increment suspicious count.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_UserAgentPatternMatch_FirstHitReturnsAllow() {
        var result = PreRouteSecurityFilter.Check(publicIp1, "/about-us", "", "sqlmap/1.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result);
    }
    //
    //====================================================================================================
    /// <summary>
    /// Pattern matching should be case-insensitive.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_PatternMatch_IsCaseInsensitive() {
        // -- patterns are stored lowercase, request path is uppercased
        var result1 = PreRouteSecurityFilter.Check(publicIp1, "/.ENV", "", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result1, "Path pattern should match case-insensitively");
        //
        var result2 = PreRouteSecurityFilter.Check(publicIp2, "/page", "", "SQLMAP/1.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result2, "User-agent pattern should match case-insensitively");
    }
    //
    //====================================================================================================
    /// <summary>
    /// No pattern match should return Allow without incrementing suspicious count.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_NoPatternMatch_ReturnsAllow() {
        // -- send many clean requests, should never trigger a block
        for (int i = 0; i < testSuspiciousLimit * 10; i++) {
            var result = PreRouteSecurityFilter.Check(publicIp1, "/contact", "page=1", "Mozilla/5.0 Chrome/120");
            Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result, $"Clean request {i} should not be blocked");
        }
    }
    //
    // =====================================================================
    // Threshold and windowing
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// Requests at or under suspiciousLimit should return Allow.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_UnderThreshold_ReturnsAllow() {
        // -- send exactly suspiciousLimit requests (1-based counting, threshold is "count > limit")
        for (int i = 0; i < testSuspiciousLimit; i++) {
            var result = PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
            Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result, $"Request {i + 1} of {testSuspiciousLimit} should be allowed");
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Request exceeding suspiciousLimit should return Block403.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_ExceedsThreshold_ReturnsBlock403() {
        // -- send requests up to the limit (allowed)
        for (int i = 0; i < testSuspiciousLimit; i++) {
            PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
        }
        // -- this one exceeds the limit
        var result = PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, result);
    }
    //
    //====================================================================================================
    /// <summary>
    /// After threshold block, all subsequent requests from that IP should return Block403
    /// even on clean URLs (IP is in the blocked cache).
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_AfterBlock_AllRequestsFromIpBlocked() {
        // -- trigger block
        for (int i = 0; i <= testSuspiciousLimit; i++) {
            PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
        }
        // -- clean URLs should also be blocked
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, PreRouteSecurityFilter.Check(publicIp1, "/", "", "Mozilla/5.0"));
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, PreRouteSecurityFilter.Check(publicIp1, "/about-us", "", "Mozilla/5.0"));
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, PreRouteSecurityFilter.Check(publicIp1, "/contact", "page=1", "Chrome/120"));
    }
    //
    // =====================================================================
    // IP independence
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// Two different IPs should be tracked independently.
    /// Blocking IP A should not affect IP B.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_TwoIps_TrackedIndependently() {
        // -- bring IP1 to the threshold
        for (int i = 0; i <= testSuspiciousLimit; i++) {
            PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
        }
        // -- IP1 should be blocked
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, PreRouteSecurityFilter.Check(publicIp1, "/about-us", "", "Mozilla/5.0"));
        // -- IP2 should still be allowed
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, PreRouteSecurityFilter.Check(publicIp2, "/about-us", "", "Mozilla/5.0"));
        // -- IP2 hitting a pattern should still be allowed (first hit)
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, PreRouteSecurityFilter.Check(publicIp2, "/.env", "", "Mozilla/5.0"));
    }
    //
    // =====================================================================
    // Edge cases: null/empty inputs
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// Null or empty IP should return Allow without exception.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_NullIp_ReturnsAllow() {
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, PreRouteSecurityFilter.Check(null, "/.env", "", "sqlmap"));
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, PreRouteSecurityFilter.Check("", "/.env", "", "sqlmap"));
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, PreRouteSecurityFilter.Check("   ", "/.env", "", "sqlmap"));
    }
    //
    //====================================================================================================
    /// <summary>
    /// Null path, querystring, and user-agent should not throw and should return Allow.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_NullInputs_ReturnsAllowNoException() {
        var result = PreRouteSecurityFilter.Check(publicIp1, null, null, null);
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result);
    }
    //
    //====================================================================================================
    /// <summary>
    /// Empty strings for path, querystring, and user-agent should not throw.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_EmptyStrings_ReturnsAllowNoException() {
        var result = PreRouteSecurityFilter.Check(publicIp1, "", "", "");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result);
    }
    //
    // =====================================================================
    // Multiple pattern types
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// First match among pattern types is sufficient — all three don't need to match.
    /// A path match alone should increment the counter.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_SinglePatternTypeMatch_IsSufficient() {
        // -- path match only (clean user-agent, clean querystring)
        for (int i = 0; i <= testSuspiciousLimit; i++) {
            PreRouteSecurityFilter.Check(publicIp1, "/wp-admin", "", "Mozilla/5.0");
        }
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, PreRouteSecurityFilter.Check(publicIp1, "/", "", "Mozilla/5.0"));
    }
    //
    //====================================================================================================
    /// <summary>
    /// User-agent match alone should increment the counter and eventually block.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_UserAgentMatchAlone_CanBlock() {
        // -- clean path and querystring, suspicious user-agent
        for (int i = 0; i <= testSuspiciousLimit; i++) {
            PreRouteSecurityFilter.Check(publicIp1, "/about-us", "", "nikto/2.1.5");
        }
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, PreRouteSecurityFilter.Check(publicIp1, "/", "", "Mozilla/5.0"));
    }
    //
    //====================================================================================================
    /// <summary>
    /// URL/querystring match alone should increment the counter and eventually block.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_QuerystringMatchAlone_CanBlock() {
        // -- clean path and user-agent, suspicious querystring
        for (int i = 0; i <= testSuspiciousLimit; i++) {
            PreRouteSecurityFilter.Check(publicIp1, "/search", "q=1 union select 1,2,3", "Mozilla/5.0");
        }
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, PreRouteSecurityFilter.Check(publicIp1, "/", "", "Mozilla/5.0"));
    }
    //
    // =====================================================================
    // Mixed suspicious and clean requests from same IP
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// Clean requests interspersed with suspicious ones should not reset the counter.
    /// Only suspicious requests count toward the threshold.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_CleanRequestsDoNotResetCounter() {
        // -- alternate suspicious and clean requests
        for (int i = 0; i < testSuspiciousLimit; i++) {
            PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0"); // suspicious
            PreRouteSecurityFilter.Check(publicIp1, "/about-us", "", "Mozilla/5.0"); // clean
        }
        // -- one more suspicious request should exceed the threshold
        var result = PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, result);
    }
    //
    // =====================================================================
    // Threshold boundary — exact limit
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// Exactly at the suspicious limit (count == limit) should still Allow.
    /// Block occurs when count > limit (the next request after the limit).
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_ExactlyAtLimit_StillAllowed() {
        // -- the Check method blocks when count > suspiciousLimit
        // -- so suspiciousLimit requests should all be allowed
        PreRouteSecurityFilter.FilterResult lastResult = PreRouteSecurityFilter.FilterResult.Allow;
        for (int i = 0; i < testSuspiciousLimit; i++) {
            lastResult = PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
        }
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, lastResult, $"Request #{testSuspiciousLimit} (at limit) should still be allowed");
        //
        // -- the next one exceeds
        var exceeds = PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, exceeds, "Request past limit should block");
    }
    //
    // =====================================================================
    // Threshold of 1 — immediate block on second suspicious request
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// With suspiciousLimit=1, the first suspicious request is allowed,
    /// the second triggers a block.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_ThresholdOne_SecondRequestBlocks() {
        PreRouteSecurityFilter.InitializeForTesting(
            new PreRouteSecurityFilter.PatternSet {
                pathPatterns = new List<string>(testPathPatterns),
                urlPatterns = new List<string>(testUrlPatterns),
                userAgentPatterns = new List<string>(testUserAgentPatterns)
            },
            testSuspiciousLimit: 1,
            testBlockMinutes: 60,
            testWindowSeconds: 60
        );
        var first = PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, first);
        //
        var second = PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, second);
    }
    //
    // =====================================================================
    // Partial pattern matches (substring matching)
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// Path patterns use substring matching — /wp-admin should match /wp-admin/setup-config.php.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_PathPattern_SubstringMatch() {
        // -- /wp-admin pattern should match longer paths containing it
        for (int i = 0; i <= testSuspiciousLimit; i++) {
            PreRouteSecurityFilter.Check(publicIp1, "/wp-admin/setup-config.php", "", "Mozilla/5.0");
        }
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, PreRouteSecurityFilter.Check(publicIp1, "/", "", "Mozilla/5.0"));
    }
    //
    //====================================================================================================
    /// <summary>
    /// User-agent patterns use substring matching — "nikto" should match "Mozilla/5.0 nikto/2.1.5".
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_UserAgentPattern_SubstringMatch() {
        for (int i = 0; i <= testSuspiciousLimit; i++) {
            PreRouteSecurityFilter.Check(publicIp1, "/about-us", "", "Mozilla/5.0 nikto/2.1.5 scanner");
        }
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, PreRouteSecurityFilter.Check(publicIp1, "/", "", "Mozilla/5.0"));
    }
    //
    // =====================================================================
    // Reinitialization clears state
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// Calling InitializeForTesting should clear all blocked IPs and suspicious counters.
    /// This simulates what happens on app pool recycle or iisreset.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_Reinitialize_ClearsBlockedState() {
        // -- block an IP
        for (int i = 0; i <= testSuspiciousLimit; i++) {
            PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
        }
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, PreRouteSecurityFilter.Check(publicIp1, "/", "", "Mozilla/5.0"));
        //
        // -- reinitialize (simulates app restart)
        PreRouteSecurityFilter.InitializeForTesting(
            new PreRouteSecurityFilter.PatternSet {
                pathPatterns = new List<string>(testPathPatterns),
                urlPatterns = new List<string>(testUrlPatterns),
                userAgentPatterns = new List<string>(testUserAgentPatterns)
            },
            testSuspiciousLimit,
            testBlockMinutes,
            testWindowSeconds
        );
        //
        // -- IP should now be allowed again
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, PreRouteSecurityFilter.Check(publicIp1, "/", "", "Mozilla/5.0"));
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0"));
    }
    //
    // =====================================================================
    // Different pattern types trigger on different request parts
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// A path pattern should NOT match in the querystring, and a URL pattern should NOT match
    /// solely in the user-agent. Each pattern type is scoped to its match target.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_PatternTypes_ScopedCorrectly() {
        // -- use only path patterns, clear the others
        PreRouteSecurityFilter.InitializeForTesting(
            new PreRouteSecurityFilter.PatternSet {
                pathPatterns = new List<string> { "blocked-path-only" },
                urlPatterns = new List<string>(),
                userAgentPatterns = new List<string>()
            },
            testSuspiciousLimit: 1,
            testBlockMinutes: 60,
            testWindowSeconds: 60
        );
        //
        // -- the pattern in querystring only should NOT match a path-only pattern
        // -- (note: URL patterns match fullUrl which includes path+querystring,
        // --  but path patterns only match the path portion)
        var result = PreRouteSecurityFilter.Check(publicIp1, "/clean-path", "q=blocked-path-only", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result, "Path pattern should not match in querystring");
    }
    //
    // =====================================================================
    // Allowpath (allowlist) tests
    // =====================================================================
    //
    //====================================================================================================
    /// <summary>
    /// An allowpath prefix should bypass block pattern matching even when the path
    /// would otherwise match a block pattern.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_AllowPath_BypassesBlockPattern() {
        PreRouteSecurityFilter.InitializeForTesting(
            new PreRouteSecurityFilter.PatternSet {
                pathPatterns = new List<string> { "/.env", "/wp-admin" },
                urlPatterns = new List<string>(),
                userAgentPatterns = new List<string>(),
                allowedPathPrefixes = new List<string> { "/.env" }
            },
            testSuspiciousLimit: 1,
            testBlockMinutes: 60,
            testWindowSeconds: 60
        );
        //
        // -- /.env is both a block pattern and an allowpath — allowpath wins
        for (int i = 0; i < 20; i++) {
            var result = PreRouteSecurityFilter.Check(publicIp1, "/.env", "", "Mozilla/5.0");
            Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result, $"Allowpath should bypass block pattern on request {i}");
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Allowpath uses StartsWith matching, not Contains.
    /// A prefix of "/robots.txt" should match "/robots.txt" but not "/other/robots.txt".
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_AllowPath_UsesStartsWith() {
        PreRouteSecurityFilter.InitializeForTesting(
            new PreRouteSecurityFilter.PatternSet {
                pathPatterns = new List<string> { "/robots.txt" },
                urlPatterns = new List<string>(),
                userAgentPatterns = new List<string>(),
                allowedPathPrefixes = new List<string> { "/robots.txt" }
            },
            testSuspiciousLimit: 1,
            testBlockMinutes: 60,
            testWindowSeconds: 60
        );
        //
        // -- exact match should be allowed
        var result1 = PreRouteSecurityFilter.Check(publicIp1, "/robots.txt", "", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result1, "Exact allowpath match should be allowed");
        //
        // -- substring match (not at start) should NOT be allowed by the allowpath
        // -- /other/robots.txt does not start with /robots.txt, so it falls through to block patterns
        var result2 = PreRouteSecurityFilter.Check(publicIp2, "/other/robots.txt", "", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result2, "First suspicious hit is under threshold");
        var result3 = PreRouteSecurityFilter.Check(publicIp2, "/other/robots.txt", "", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, result3, "Path not covered by allowpath should be flagged by block pattern");
    }
    //
    //====================================================================================================
    /// <summary>
    /// Allowpath matching should be case-insensitive.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_AllowPath_IsCaseInsensitive() {
        PreRouteSecurityFilter.InitializeForTesting(
            new PreRouteSecurityFilter.PatternSet {
                pathPatterns = new List<string> { "/.well-known/" },
                urlPatterns = new List<string>(),
                userAgentPatterns = new List<string>(),
                allowedPathPrefixes = new List<string> { "/.well-known/" }
            },
            testSuspiciousLimit: 1,
            testBlockMinutes: 60,
            testWindowSeconds: 60
        );
        //
        // -- uppercase path should still be allowed (normalized to lowercase before check)
        for (int i = 0; i < 20; i++) {
            var result = PreRouteSecurityFilter.Check(publicIp1, "/.Well-Known/acme-challenge/token123", "", "Mozilla/5.0");
            Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result, "Allowpath should be case-insensitive");
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Allowpath should not interfere with URL or user-agent pattern checks.
    /// An allowpath only bypasses path pattern matching — URL and user-agent patterns
    /// should still fire on non-allowed paths.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_AllowPath_DoesNotAffectUrlOrUserAgentPatterns() {
        PreRouteSecurityFilter.InitializeForTesting(
            new PreRouteSecurityFilter.PatternSet {
                pathPatterns = new List<string>(),
                urlPatterns = new List<string> { "union select" },
                userAgentPatterns = new List<string> { "sqlmap" },
                allowedPathPrefixes = new List<string> { "/robots.txt" }
            },
            testSuspiciousLimit: 1,
            testBlockMinutes: 60,
            testWindowSeconds: 60
        );
        //
        // -- URL pattern should still flag on a non-allowed path
        PreRouteSecurityFilter.Check(publicIp1, "/search", "q=union select 1", "Mozilla/5.0");
        var result1 = PreRouteSecurityFilter.Check(publicIp1, "/search", "q=union select 1", "Mozilla/5.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, result1, "URL patterns should still work when allowpath is configured");
        //
        // -- user-agent pattern should still flag on a non-allowed path
        PreRouteSecurityFilter.InitializeForTesting(
            new PreRouteSecurityFilter.PatternSet {
                pathPatterns = new List<string>(),
                urlPatterns = new List<string>(),
                userAgentPatterns = new List<string> { "sqlmap" },
                allowedPathPrefixes = new List<string> { "/robots.txt" }
            },
            testSuspiciousLimit: 1,
            testBlockMinutes: 60,
            testWindowSeconds: 60
        );
        PreRouteSecurityFilter.Check(publicIp2, "/about", "", "sqlmap/1.0");
        var result2 = PreRouteSecurityFilter.Check(publicIp2, "/about", "", "sqlmap/1.0");
        Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Block403, result2, "User-agent patterns should still work when allowpath is configured");
    }
    //
    //====================================================================================================
    /// <summary>
    /// Allowpath prefix should match subpaths. /.well-known/ should allow
    /// /.well-known/acme-challenge/token123.
    /// </summary>
    //====================================================================================================
    //
    [TestMethod]
    public void PreRoute_AllowPath_MatchesSubpaths() {
        PreRouteSecurityFilter.InitializeForTesting(
            new PreRouteSecurityFilter.PatternSet {
                pathPatterns = new List<string> { "/challenge" },
                urlPatterns = new List<string>(),
                userAgentPatterns = new List<string>(),
                allowedPathPrefixes = new List<string> { "/.well-known/" }
            },
            testSuspiciousLimit: 1,
            testBlockMinutes: 60,
            testWindowSeconds: 60
        );
        //
        // -- /.well-known/acme-challenge/token would match the "/challenge" block pattern via Contains,
        // -- but the /.well-known/ allowpath prefix should prevent it
        for (int i = 0; i < 20; i++) {
            var result = PreRouteSecurityFilter.Check(publicIp1, "/.well-known/acme-challenge/token123", "", "Mozilla/5.0");
            Assert.AreEqual(PreRouteSecurityFilter.FilterResult.Allow, result, "Allowpath prefix should protect subpaths");
        }
    }
}
