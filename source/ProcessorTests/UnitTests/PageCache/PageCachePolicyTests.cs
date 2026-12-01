using Contensive.Models.Db;
using Contensive.Processor.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.Linq;

namespace Contensive.Processor.Tests.UnitTests.PageCache;
//
//====================================================================================================
/// <summary>
/// Page cache step 3: truth-table tests for PageCachePolicy (request, session, doc and store eligibility, key builder).
/// No database required. PageCachePolicy.cs (and SessionFingerprintPolicy.cs) are compiled into this project as
/// linked source files because Processor is strong-named and this test project is not.
/// </summary>
[TestClass()]
public class PageCachePolicyTests {
    //
    private const string sessionVisitCookie = "appvisit";
    private const string sessionVisitorCookie = "appvisitor";
    //
    // -- a request that is eligible and may be stored; each test changes one fact
    private static PageCacheRequestFacts eligibleRequest() {
        return new PageCacheRequestFacts {
            mode = PageCacheMode.on,
            anonymousUserResponseId = 0,
            stagingGateActive = false,
            domainName = "example.com",
            requestMethod = "GET",
            formCount = 0,
            fileCount = 0,
            hasAuthorizationHeader = false,
            routeOverride = "",
            remoteMethodAddonArgument = "",
            queryKeys = new List<string>(),
            ignoreQueryKeys = PageCachePolicy.defaultIgnoreQueryKeys,
            cookieNames = new List<string>(),
            sessionCookieNames = new List<string> { sessionVisitCookie, sessionVisitorCookie },
            ignoreCookiePrefixes = PageCachePolicy.defaultIgnoreCookiePrefixes,
            isAdminRoute = false,
            isRemoteMethodOrLinkForwardRoute = false
        };
    }
    //
    // -- a render that may be stored; each test changes one fact
    private static PageCacheStoreFacts storableRender() {
        return new PageCacheStoreFacts {
            requestDecision = new PageCacheRequestDecision { eligible = true, storeAllowed = true },
            responseStatus = "200 OK",
            redirectUrl = "",
            contentType = "text/html",
            html = "<html><head></head><body><p>hello</p></body></html>",
            maxKb = PageCachePolicy.defaultMaxKb,
            executedAddonIds = new List<int> { 1, 2 },
            addonPageCacheSafe = new Dictionary<int, bool> { { 1, true }, { 2, true }, { 3, false } },
            canonicalRoute = true,
            requestPathPage = "/about",
            renderedPageId = 10,
            domainRootPageId = 5,
            domainName = "example.com",
            requestHost = "example.com",
            requestSecure = true,
            requestPort = 443,
            blockReason = "",
            errorCount = 0,
            redirectCalled = false,
            pageChain = new List<PageCachePageFacts> { new PageCachePageFacts { id = 10 }, new PageCachePageFacts { id = 5 } }
        };
    }
    //
    private static void assertNotEligible(PageCacheRequestFacts facts) {
        PageCacheRequestDecision decision = PageCachePolicy.getRequestDecision(facts);
        Assert.IsFalse(decision.eligible, "not eligible");
        Assert.IsFalse(decision.storeAllowed, "store not allowed");
        Assert.AreNotEqual("", decision.reason, "reason given");
    }
    //
    private static void assertNoStore(PageCacheStoreFacts facts) {
        PageCacheStoreDecision decision = PageCachePolicy.getStoreDecision(facts);
        Assert.IsFalse(decision.store, "not stored");
        Assert.IsTrue(decision.reasons.Count > 0, "reason given");
    }
    //
    //====================================================================================================
    // -- mode
    //
    [TestMethod]
    public void Mode_Parse() {
        Assert.AreEqual(PageCacheMode.off, PageCachePolicy.parseMode(null));
        Assert.AreEqual(PageCacheMode.off, PageCachePolicy.parseMode(""));
        Assert.AreEqual(PageCacheMode.off, PageCachePolicy.parseMode("off"));
        Assert.AreEqual(PageCacheMode.off, PageCachePolicy.parseMode("yes"));
        Assert.AreEqual(PageCacheMode.off, PageCachePolicy.parseMode("1"));
        Assert.AreEqual(PageCacheMode.observe, PageCachePolicy.parseMode("observe"));
        Assert.AreEqual(PageCacheMode.observe, PageCachePolicy.parseMode(" Observe "));
        Assert.AreEqual(PageCacheMode.on, PageCachePolicy.parseMode("on"));
        Assert.AreEqual(PageCacheMode.on, PageCachePolicy.parseMode("ON"));
    }
    //
    [TestMethod]
    public void Request_ModeOff_NotEligible() {
        var facts = eligibleRequest();
        facts.mode = PageCacheMode.off;
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_ModeObserve_Eligible() {
        var facts = eligibleRequest();
        facts.mode = PageCacheMode.observe;
        Assert.IsTrue(PageCachePolicy.getRequestDecision(facts).eligible);
    }
    //
    [TestMethod]
    public void Request_Baseline_EligibleAndStoreAllowed() {
        PageCacheRequestDecision decision = PageCachePolicy.getRequestDecision(eligibleRequest());
        Assert.IsTrue(decision.eligible);
        Assert.IsTrue(decision.storeAllowed);
        Assert.AreEqual("", decision.reason);
    }
    //
    [TestMethod]
    public void Request_NullFacts_NotEligible() {
        assertNotEligible(null);
    }
    //
    //====================================================================================================
    // -- site
    //
    [TestMethod]
    public void Request_AnonymousBlocking_NotEligible() {
        var facts = eligibleRequest();
        facts.anonymousUserResponseId = 2;
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_StagingGate_NotEligible() {
        var facts = eligibleRequest();
        facts.stagingGateActive = true;
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_WildcardDomain_NotEligible() {
        var facts = eligibleRequest();
        facts.domainName = "*";
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_EmptyDomain_NotEligible() {
        var facts = eligibleRequest();
        facts.domainName = "";
        assertNotEligible(facts);
    }
    //
    //====================================================================================================
    // -- method
    //
    [TestMethod]
    [DataRow("POST")]
    [DataRow("HEAD")]
    [DataRow("PUT")]
    [DataRow("DELETE")]
    [DataRow("OPTIONS")]
    [DataRow("")]
    [DataRow("get")]
    public void Request_MethodNotGet_NotEligible(string method) {
        // -- requestMethod is upper case from WebServerController; anything else, including empty (unknown host), fails closed
        var facts = eligibleRequest();
        facts.requestMethod = method;
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_NullMethod_NotEligible() {
        var facts = eligibleRequest();
        facts.requestMethod = null;
        assertNotEligible(facts);
    }
    //
    //====================================================================================================
    // -- form, files, authorization, route arguments
    //
    [TestMethod]
    public void Request_Form_NotEligible() {
        var facts = eligibleRequest();
        facts.formCount = 1;
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_Files_NotEligible() {
        var facts = eligibleRequest();
        facts.fileCount = 1;
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_Authorization_NotEligible() {
        var facts = eligibleRequest();
        facts.hasAuthorizationHeader = true;
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_RemoteMethodAddonArgument_NotEligible() {
        var facts = eligibleRequest();
        facts.remoteMethodAddonArgument = "someRemote";
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_RouteOverride_NotEligible() {
        var facts = eligibleRequest();
        facts.routeOverride = "/admin";
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_AdminRoute_NotEligible() {
        var facts = eligibleRequest();
        facts.isAdminRoute = true;
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_RemoteMethodOrLinkForwardRoute_NotEligible() {
        var facts = eligibleRequest();
        facts.isRemoteMethodOrLinkForwardRoute = true;
        assertNotEligible(facts);
    }
    //
    //====================================================================================================
    // -- query allowlist (M3)
    //
    [TestMethod]
    public void Request_UnknownQueryKey_NotEligible() {
        var facts = eligibleRequest();
        facts.queryKeys = new List<string> { "bid" };
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_AllowlistedQueryKey_ServeAllowedStoreRefused() {
        var facts = eligibleRequest();
        facts.queryKeys = new List<string> { "gclid", "UTM_SOURCE" };
        PageCacheRequestDecision decision = PageCachePolicy.getRequestDecision(facts);
        Assert.IsTrue(decision.eligible, "serve allowed");
        Assert.IsFalse(decision.storeAllowed, "store refused");
    }
    //
    [TestMethod]
    public void Request_AllowlistedPlusUnknownQueryKey_NotEligible() {
        var facts = eligibleRequest();
        facts.queryKeys = new List<string> { "gclid", "page" };
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_QueryKeyWithEmptyAllowlist_NotEligible() {
        var facts = eligibleRequest();
        facts.ignoreQueryKeys = "";
        facts.queryKeys = new List<string> { "gclid" };
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Store_AllowlistedQueryKeyPresent_NoStore() {
        var request = eligibleRequest();
        request.queryKeys = new List<string> { "fbclid" };
        var facts = storableRender();
        facts.requestDecision = PageCachePolicy.getRequestDecision(request);
        assertNoStore(facts);
    }
    //
    //====================================================================================================
    // -- log text (S4 m6)
    //
    [TestMethod]
    public void SanitizeForLog_RemovesControlCharactersAndCapsLength() {
        Assert.AreEqual("", PageCachePolicy.sanitizeForLog(null));
        Assert.AreEqual("abc", PageCachePolicy.sanitizeForLog("abc"));
        Assert.AreEqual("evilFAKE LINE", PageCachePolicy.sanitizeForLog("evil\r\nFAKE LINE"));
        Assert.AreEqual("ab", PageCachePolicy.sanitizeForLog("a\tb\u0000\u0085\u2028\u2029\u001b"));
        Assert.AreEqual("ab", PageCachePolicy.sanitizeForLog("a\u202Ab\u202B\u202C\u202D\u202E\u2066\u2067\u2068\u2069"), "bidi overrides and isolates removed");
        Assert.AreEqual("a\u202Fb\u2065\u206A", PageCachePolicy.sanitizeForLog("a\u202Fb\u2065\u206A"), "neighbours of the bidi ranges are kept");
        string longText = new string('x', 500);
        string capped = PageCachePolicy.sanitizeForLog(longText);
        Assert.AreEqual(PageCachePolicy.logTextMaxLength, capped.Length);
        Assert.IsTrue(capped.EndsWith("..."));
        Assert.AreEqual(new string('y', 64), PageCachePolicy.sanitizeForLog(new string('y', 64)), "exactly the cap is kept");
        Assert.AreEqual(10, PageCachePolicy.sanitizeForLog($"{new string('z', 20)}\n", 10).Length);
    }
    //
    [TestMethod]
    public void Request_CookieNameWithNewline_ReasonSanitized() {
        var facts = eligibleRequest();
        facts.cookieNames = new List<string> { $"bad\r\n{new string('c', 200)}" };
        PageCacheRequestDecision decision = PageCachePolicy.getRequestDecision(facts);
        Assert.IsFalse(decision.eligible);
        Assert.IsTrue(decision.reason.IndexOf('\n') < 0 && decision.reason.IndexOf('\r') < 0, "no CR or LF");
        Assert.IsTrue(decision.reason.Length < 64 + 40, "capped");
    }
    //
    [TestMethod]
    public void Request_QueryKeyWithNewline_ReasonSanitized() {
        var facts = eligibleRequest();
        facts.queryKeys = PageCachePolicy.parseRawQueryKeys("/about?x%0D%0Ainjected=1");
        PageCacheRequestDecision decision = PageCachePolicy.getRequestDecision(facts);
        Assert.IsFalse(decision.eligible);
        Assert.AreEqual("query key [xinjected] not allowed", decision.reason);
    }
    //
    [TestMethod]
    public void Store_PathWithNewline_ReasonSanitized() {
        var facts = storableRender();
        facts.canonicalRoute = false;
        facts.requestPathPage = "/a\nb";
        PageCacheStoreDecision decision = PageCachePolicy.getStoreDecision(facts);
        CollectionAssert.Contains(decision.reasons, "request path [/ab] is not the canonical path of the page");
    }
    //
    //====================================================================================================
    // -- user errors at store (S4 m5)
    //
    [TestMethod]
    public void Store_UserErrorDuringRender_NoStore() {
        var facts = storableRender();
        facts.userErrorCount = 1;
        PageCacheStoreDecision decision = PageCachePolicy.getStoreDecision(facts);
        Assert.IsFalse(decision.store);
        CollectionAssert.Contains(decision.reasons, "user errors [1]");
    }
    //
    [TestMethod]
    public void Store_NoUserErrors_Stores() {
        var facts = storableRender();
        facts.userErrorCount = 0;
        Assert.IsTrue(PageCachePolicy.getStoreDecision(facts).store);
    }
    //
    //====================================================================================================
    // -- Redis configured but not connected (S0 C8, S5 gap 5)
    //
    [TestMethod]
    public void RemoteCacheUnavailable_TruthTable() {
        Assert.IsFalse(PageCachePolicy.isRemoteCacheUnavailable(false, false, null), "no remote cache configured");
        Assert.IsTrue(PageCachePolicy.isRemoteCacheUnavailable(true, false, null), "configured, not initialized (connect failed or back-off)");
        Assert.IsTrue(PageCachePolicy.isRemoteCacheUnavailable(true, false, true), "not initialized wins");
        Assert.IsTrue(PageCachePolicy.isRemoteCacheUnavailable(true, true, false), "initialized, connection reconnecting");
        Assert.IsFalse(PageCachePolicy.isRemoteCacheUnavailable(true, true, true), "connected");
        Assert.IsFalse(PageCachePolicy.isRemoteCacheUnavailable(true, true, null), "initialized, no connection object");
    }
    //
    //====================================================================================================
    // -- cache topology (S4 m4, D8)
    //
    [TestMethod]
    [DataRow(true, true, true, true, DisplayName = "remote with local memory and file: refused")]
    [DataRow(true, true, false, true, DisplayName = "remote with local memory: refused")]
    [DataRow(true, false, true, true, DisplayName = "remote with local file: refused")]
    [DataRow(true, false, false, false, DisplayName = "remote only")]
    [DataRow(false, true, true, false, DisplayName = "local memory and file, no remote (single server)")]
    [DataRow(false, true, false, false, DisplayName = "local memory only (single server)")]
    [DataRow(false, false, true, false, DisplayName = "local file only (single server)")]
    [DataRow(false, false, false, false, DisplayName = "no cache")]
    public void LocalTierInFrontOfRemote(bool remote, bool memory, bool file, bool expected) {
        Assert.AreEqual(expected, PageCachePolicy.isLocalTierInFrontOfRemoteCache(remote, memory, file));
    }
    //
    [TestMethod]
    public void Request_FragmentInRawUrl_NotEligible() {
        Assert.IsTrue(PageCachePolicy.hasUrlFragment("/about#x"));
        Assert.IsTrue(PageCachePolicy.hasUrlFragment("/about#junk?a=1"));
        Assert.IsFalse(PageCachePolicy.hasUrlFragment("/about"));
        Assert.IsFalse(PageCachePolicy.hasUrlFragment(""));
        Assert.IsFalse(PageCachePolicy.hasUrlFragment(null));
        var facts = eligibleRequest();
        facts.rawUrlHasFragment = PageCachePolicy.hasUrlFragment("/about#x");
        PageCacheRequestDecision decision = PageCachePolicy.getRequestDecision(facts);
        Assert.IsFalse(decision.eligible);
        Assert.AreEqual("fragment in request path", decision.reason);
        facts.rawUrlHasFragment = PageCachePolicy.hasUrlFragment("/about");
        Assert.IsTrue(PageCachePolicy.getRequestDecision(facts).eligible);
    }
    //
    //====================================================================================================
    // -- raw query (S4 M1)
    //
    [TestMethod]
    public void RawQuery_ParseNames() {
        CollectionAssert.AreEqual(new List<string>(), PageCachePolicy.parseRawQueryKeys(null));
        CollectionAssert.AreEqual(new List<string>(), PageCachePolicy.parseRawQueryKeys("/about"));
        CollectionAssert.AreEqual(new List<string> { "" }, PageCachePolicy.parseRawQueryKeys("/about?"));
        CollectionAssert.AreEqual(new List<string> { "" }, PageCachePolicy.parseRawQueryKeys("/about?junk"));
        CollectionAssert.AreEqual(new List<string> { "" }, PageCachePolicy.parseRawQueryKeys("/about?=x"));
        CollectionAssert.AreEqual(new List<string> { "gclid", "", "utm_source" }, PageCachePolicy.parseRawQueryKeys("/about?gclid=1&&utm_source=2"));
        CollectionAssert.AreEqual(new List<string> { "gclid", "" }, PageCachePolicy.parseRawQueryKeys("/about?gclid=1&"));
        CollectionAssert.AreEqual(new List<string> { "utm_source", "a b" }, PageCachePolicy.parseRawQueryKeys("/about?utm%5Fsource=1&a+b=2#frag"));
        CollectionAssert.AreEqual(new List<string> { "bad%zz" }, PageCachePolicy.parseRawQueryKeys("/about?bad%zz=1"));
    }
    //
    [TestMethod]
    public void Request_RawQueryWithoutName_NotEligible() {
        foreach (string rawUrl in new[] { "/alias?junk", "/alias?=x", "/alias?", "/alias?gclid=1&&fbclid=2", "/alias?gclid=1&junk" }) {
            var facts = eligibleRequest();
            facts.queryKeys = PageCachePolicy.parseRawQueryKeys(rawUrl);
            PageCacheRequestDecision decision = PageCachePolicy.getRequestDecision(facts);
            Assert.IsFalse(decision.eligible, rawUrl);
            Assert.IsFalse(decision.storeAllowed, rawUrl);
            Assert.AreEqual("query segment without a name", decision.reason, rawUrl);
        }
    }
    //
    [TestMethod]
    public void Request_RawQueryAllowlistedOnly_ServeAllowedStoreRefused() {
        var facts = eligibleRequest();
        facts.queryKeys = PageCachePolicy.parseRawQueryKeys("/alias?gclid=abc&utm_source=x");
        PageCacheRequestDecision decision = PageCachePolicy.getRequestDecision(facts);
        Assert.IsTrue(decision.eligible);
        Assert.IsFalse(decision.storeAllowed);
    }
    //
    [TestMethod]
    public void Request_RawQueryUnknownName_NotEligible() {
        var facts = eligibleRequest();
        facts.queryKeys = PageCachePolicy.parseRawQueryKeys("/alias?bid=5");
        assertNotEligible(facts);
    }
    //
    //====================================================================================================
    // -- cookie allowlist (B3)
    //
    [TestMethod]
    public void Request_UnknownCookie_NotEligible() {
        var facts = eligibleRequest();
        facts.cookieNames = new List<string> { sessionVisitCookie, "cart" };
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_SessionCookies_Eligible() {
        var facts = eligibleRequest();
        facts.cookieNames = new List<string> { sessionVisitCookie, sessionVisitorCookie };
        PageCacheRequestDecision decision = PageCachePolicy.getRequestDecision(facts);
        Assert.IsTrue(decision.eligible);
        Assert.IsTrue(decision.storeAllowed);
    }
    //
    [TestMethod]
    public void Request_AllowlistedCookies_Eligible() {
        var facts = eligibleRequest();
        facts.cookieNames = new List<string> { sessionVisitCookie, "_ga", "_ga_ABC123", "_gcl_au", "_fbp" };
        PageCacheRequestDecision decision = PageCachePolicy.getRequestDecision(facts);
        Assert.IsTrue(decision.eligible);
        Assert.IsTrue(decision.storeAllowed);
    }
    //
    [TestMethod]
    public void Request_CookiePrefixIsCaseSensitive_NotEligible() {
        var facts = eligibleRequest();
        facts.cookieNames = new List<string> { "_GA" };
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_CookieWithEmptyAllowlist_NotEligible() {
        var facts = eligibleRequest();
        facts.ignoreCookiePrefixes = "";
        facts.cookieNames = new List<string> { "_ga" };
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_CookieThatOnlyContainsSessionName_NotEligible() {
        var facts = eligibleRequest();
        facts.cookieNames = new List<string> { $"{sessionVisitCookie}x" };
        assertNotEligible(facts);
    }
    //
    [TestMethod]
    public void Request_AspNetSessionIdCookie_DefaultList_Eligible() {
        var facts = eligibleRequest();
        facts.cookieNames = new List<string> { sessionVisitCookie, "ASP.NET_SessionId" };
        Assert.IsTrue(PageCachePolicy.getRequestDecision(facts).eligible);
    }
    //
    [TestMethod]
    [DataRow("otherappvisit")]
    [DataRow("otherappvisitor")]
    [DataRow("MindabilityVisitor")]
    public void Request_OtherContensiveAppSessionCookie_Eligible(string cookieName) {
        var facts = eligibleRequest();
        facts.ignoreCookiePrefixes = "";
        facts.cookieNames = new List<string> { sessionVisitCookie, cookieName };
        Assert.IsTrue(PageCachePolicy.getRequestDecision(facts).eligible, cookieName);
    }
    //
    [TestMethod]
    [DataRow("visit")]
    [DataRow("visitor")]
    [DataRow("visitorcount")]
    [DataRow("cart")]
    public void Request_NotOtherAppSessionCookie_NotEligible(string cookieName) {
        var facts = eligibleRequest();
        facts.ignoreCookiePrefixes = "";
        facts.cookieNames = new List<string> { cookieName };
        assertNotEligible(facts);
    }
    //
    //====================================================================================================
    // -- session: person types 0-3 x admin/developer, authenticated, debugging
    //
    [TestMethod]
    [DataRow(PersonTypeEnum.Unknown, false, false, false)]
    [DataRow(PersonTypeEnum.Bot, false, false, true)]
    [DataRow(PersonTypeEnum.Guest, false, false, true)]
    [DataRow(PersonTypeEnum.Contact, false, false, false)]
    [DataRow(PersonTypeEnum.Unknown, true, false, false)]
    [DataRow(PersonTypeEnum.Bot, true, false, false)]
    [DataRow(PersonTypeEnum.Guest, true, false, false)]
    [DataRow(PersonTypeEnum.Contact, true, false, false)]
    [DataRow(PersonTypeEnum.Unknown, false, true, false)]
    [DataRow(PersonTypeEnum.Bot, false, true, false)]
    [DataRow(PersonTypeEnum.Guest, false, true, false)]
    [DataRow(PersonTypeEnum.Contact, false, true, false)]
    [DataRow(PersonTypeEnum.Guest, true, true, false)]
    public void Session_PersonTypeAdminDeveloper(PersonTypeEnum personType, bool isAdmin, bool isDeveloper, bool expected) {
        Assert.AreEqual(expected, PageCachePolicy.isSessionEligible(false, (int)personType, isAdmin, isDeveloper, false));
    }
    //
    [TestMethod]
    public void Session_UndefinedPersonType_NotEligible() {
        Assert.IsFalse(PageCachePolicy.isSessionEligible(false, 99, false, false, false));
        Assert.IsFalse(PageCachePolicy.isSessionEligible(false, -1, false, false, false));
    }
    //
    [TestMethod]
    [DataRow(PersonTypeEnum.Bot)]
    [DataRow(PersonTypeEnum.Guest)]
    public void Session_Authenticated_NotEligible(PersonTypeEnum personType) {
        Assert.IsFalse(PageCachePolicy.isSessionEligible(true, (int)personType, false, false, false));
    }
    //
    [TestMethod]
    [DataRow(PersonTypeEnum.Bot)]
    [DataRow(PersonTypeEnum.Guest)]
    public void Session_Debugging_NotEligible(PersonTypeEnum personType) {
        Assert.IsFalse(PageCachePolicy.isSessionEligible(false, (int)personType, false, false, true));
    }
    //
    //====================================================================================================
    // -- doc
    //
    [TestMethod]
    public void Doc_Eligibility() {
        Assert.IsTrue(PageCachePolicy.isDocEligible(true, "", 0));
        Assert.IsTrue(PageCachePolicy.isDocEligible(true, null, 0));
        Assert.IsFalse(PageCachePolicy.isDocEligible(false, "", 0), "processing stopped");
        Assert.IsFalse(PageCachePolicy.isDocEligible(true, "/somewhere", 0), "redirect set during session or OnNewVisit");
        Assert.IsFalse(PageCachePolicy.isDocEligible(true, "", 1), "user error");
    }
    //
    //====================================================================================================
    // -- store
    //
    [TestMethod]
    public void Store_Baseline_Stored() {
        PageCacheStoreDecision decision = PageCachePolicy.getStoreDecision(storableRender());
        Assert.IsTrue(decision.store, string.Join("; ", decision.reasons));
        Assert.AreEqual(0, decision.reasons.Count);
        Assert.AreEqual(0, decision.unflaggedAddonIds.Count);
    }
    //
    [TestMethod]
    public void Store_NullFacts_NoStore() {
        assertNoStore(null);
    }
    //
    [TestMethod]
    public void Store_RequestNotEligible_NoStore() {
        var facts = storableRender();
        facts.requestDecision = new PageCacheRequestDecision { eligible = false, storeAllowed = false, reason = "x" };
        assertNoStore(facts);
        facts.requestDecision = null;
        assertNoStore(facts);
    }
    //
    [TestMethod]
    [DataRow("")]
    [DataRow("404 Not Found")]
    [DataRow("500 Internal Server Error")]
    [DataRow("301 Moved Permanently")]
    [DataRow("2000")]
    public void Store_StatusNot200_NoStore(string status) {
        var facts = storableRender();
        facts.responseStatus = status;
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_Status200Forms_Stored() {
        var facts = storableRender();
        facts.responseStatus = "200";
        Assert.IsTrue(PageCachePolicy.getStoreDecision(facts).store);
    }
    //
    [TestMethod]
    public void Store_RedirectUrl_NoStore() {
        var facts = storableRender();
        facts.redirectUrl = "/elsewhere";
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_RedirectCalled_NoStore() {
        // -- e.g. the blank-link guard returns a "Redirecting to" div with no redirect url set (M1)
        var facts = storableRender();
        facts.redirectCalled = true;
        assertNoStore(facts);
    }
    //
    [TestMethod]
    [DataRow("application/json")]
    [DataRow("text/plain")]
    [DataRow("")]
    public void Store_ContentTypeNotHtml_NoStore(string contentType) {
        var facts = storableRender();
        facts.contentType = contentType;
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_ContentTypeHtmlWithCharset_Stored() {
        var facts = storableRender();
        facts.contentType = "text/html; charset=utf-8";
        Assert.IsTrue(PageCachePolicy.getStoreDecision(facts).store);
    }
    //
    [TestMethod]
    public void Store_ErrorCount_NoStore() {
        var facts = storableRender();
        facts.errorCount = 1;
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_BlockReason_NoStore() {
        var facts = storableRender();
        facts.blockReason = "csrf token issued";
        PageCacheStoreDecision decision = PageCachePolicy.getStoreDecision(facts);
        Assert.IsFalse(decision.store);
        Assert.IsTrue(decision.reasons.Contains("csrf token issued"));
    }
    //
    [TestMethod]
    public void Store_EmptyBody_NoStore() {
        var facts = storableRender();
        facts.html = "";
        assertNoStore(facts);
        facts.html = null;
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_NoBodyEndTag_NoStore() {
        var facts = storableRender();
        facts.html = "<div>Server Error</div>";
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_TooLarge_NoStore() {
        var facts = storableRender();
        facts.maxKb = 1;
        facts.html = $"<html><body>{new string('x', 1100)}</body></html>";
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_JustUnderMax_Stored() {
        var facts = storableRender();
        facts.maxKb = 1;
        string shell = "<html><body></body></html>";
        facts.html = $"<html><body>{new string('x', 1024 - shell.Length)}</body></html>";
        Assert.AreEqual(1024, facts.html.Length);
        Assert.IsTrue(PageCachePolicy.getStoreDecision(facts).store);
    }
    //
    //====================================================================================================
    // -- addon allowlist (default-deny, S0 C1)
    //
    [TestMethod]
    public void Store_UnflaggedAddon_NoStore() {
        var facts = storableRender();
        facts.executedAddonIds = new List<int> { 1, 3 };
        PageCacheStoreDecision decision = PageCachePolicy.getStoreDecision(facts);
        Assert.IsFalse(decision.store);
        CollectionAssert.AreEqual(new List<int> { 3 }, decision.unflaggedAddonIds);
    }
    //
    [TestMethod]
    public void Store_UnknownAddonId_NoStore() {
        // -- an id not in the addon cache (inactive or deleted) counts as unsafe
        var facts = storableRender();
        facts.executedAddonIds = new List<int> { 1, 99 };
        PageCacheStoreDecision decision = PageCachePolicy.getStoreDecision(facts);
        Assert.IsFalse(decision.store);
        CollectionAssert.AreEqual(new List<int> { 99 }, decision.unflaggedAddonIds);
    }
    //
    [TestMethod]
    public void Store_RepeatedAddonIds_ListedOnce() {
        var facts = storableRender();
        facts.executedAddonIds = new List<int> { 3, 1, 3, 3 };
        PageCacheStoreDecision decision = PageCachePolicy.getStoreDecision(facts);
        CollectionAssert.AreEqual(new List<int> { 3 }, decision.unflaggedAddonIds);
    }
    //
    [TestMethod]
    public void Store_NullAddonDictionary_AnyAddonNoStore() {
        var facts = storableRender();
        facts.addonPageCacheSafe = null;
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_NoAddonsExecuted_Stored() {
        var facts = storableRender();
        facts.executedAddonIds = new List<int>();
        Assert.IsTrue(PageCachePolicy.getStoreDecision(facts).store);
    }
    //
    //====================================================================================================
    // -- canonical path and domain (M2)
    //
    [TestMethod]
    public void Store_NonCanonicalPath_NoStore() {
        var facts = storableRender();
        facts.canonicalRoute = false;
        facts.requestPathPage = "/About";
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_UnknownPathRendersLanding_NoStore() {
        // -- /x1 has no route and renders the landing page at 200: not canonical
        var facts = storableRender();
        facts.canonicalRoute = false;
        facts.requestPathPage = "/x1";
        facts.renderedPageId = 5;
        facts.domainRootPageId = 5;
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_RootPathLandingPage_Stored() {
        var facts = storableRender();
        facts.canonicalRoute = false;
        facts.requestPathPage = "/";
        facts.renderedPageId = 5;
        facts.domainRootPageId = 5;
        Assert.IsTrue(PageCachePolicy.getStoreDecision(facts).store);
    }
    //
    [TestMethod]
    public void Store_RootPathOtherPage_NoStore() {
        // -- e.g. a header bid selected another page on GET /
        var facts = storableRender();
        facts.canonicalRoute = false;
        facts.requestPathPage = "/";
        facts.renderedPageId = 10;
        facts.domainRootPageId = 5;
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_RootPathNoPage_NoStore() {
        var facts = storableRender();
        facts.canonicalRoute = false;
        facts.requestPathPage = "/";
        facts.renderedPageId = 0;
        facts.domainRootPageId = 0;
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_WildcardDomain_NoStore() {
        var facts = storableRender();
        facts.domainName = "*";
        facts.requestHost = "*";
        assertNoStore(facts);
    }
    //
    //====================================================================================================
    // -- host and port (S0 C3)
    //
    [TestMethod]
    public void Store_HostCaseDiffers_NoStore() {
        var facts = storableRender();
        facts.requestHost = "EXAMPLE.com";
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_HostDiffers_NoStore() {
        var facts = storableRender();
        facts.requestHost = "www.example.com";
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_HostWithPort_NoStore() {
        var facts = storableRender();
        facts.requestHost = "example.com:8080";
        assertNoStore(facts);
    }
    //
    [TestMethod]
    [DataRow(true, 8443)]
    [DataRow(true, 80)]
    [DataRow(true, 0)]
    [DataRow(false, 8080)]
    [DataRow(false, 443)]
    [DataRow(false, 0)]
    public void Store_NonDefaultPort_NoStore(bool secure, int port) {
        var facts = storableRender();
        facts.requestSecure = secure;
        facts.requestPort = port;
        assertNoStore(facts);
    }
    //
    [TestMethod]
    [DataRow(true, 443)]
    [DataRow(false, 80)]
    public void Store_DefaultPort_Stored(bool secure, int port) {
        var facts = storableRender();
        facts.requestSecure = secure;
        facts.requestPort = port;
        Assert.IsTrue(PageCachePolicy.getStoreDecision(facts).store);
    }
    //
    [TestMethod]
    public void Request_HostCaseDiffers_ServeStillAllowed() {
        // -- C3: a wrong-case host may be served (the key lower-cases the host) but never stored
        PageCacheRequestDecision decision = PageCachePolicy.getRequestDecision(eligibleRequest());
        Assert.IsTrue(decision.eligible);
        Assert.AreEqual(
            PageCachePolicy.getCacheKey(true, "example.com", "/about", false),
            PageCachePolicy.getCacheKey(true, "EXAMPLE.com", "/about", false));
    }
    //
    //====================================================================================================
    // -- page chain
    //
    [TestMethod]
    public void Store_AncestorBlockContent_NoStore() {
        var facts = storableRender();
        facts.pageChain = new List<PageCachePageFacts> { new PageCachePageFacts { id = 10 }, new PageCachePageFacts { id = 5, blockContent = true } };
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_BlockPage_NoStore() {
        var facts = storableRender();
        facts.pageChain = new List<PageCachePageFacts> { new PageCachePageFacts { id = 10, blockPage = true } };
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_AncestorBlockPageCache_NoStore() {
        var facts = storableRender();
        facts.pageChain = new List<PageCachePageFacts> { new PageCachePageFacts { id = 10 }, new PageCachePageFacts { id = 5, blockPageCache = true } };
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_TriggerWithAction_NoStore() {
        foreach (var page in new[] {
            new PageCachePageFacts { id = 10, triggerConditionId = 1, triggerSendSystemEmailId = 3 },
            new PageCachePageFacts { id = 10, triggerConditionId = 2, triggerAddGroupId = 4 },
            new PageCachePageFacts { id = 10, triggerConditionId = 3, triggerRemoveGroupId = 5 }
        }) {
            var facts = storableRender();
            facts.pageChain = new List<PageCachePageFacts> { page };
            assertNoStore(facts);
        }
    }
    //
    [TestMethod]
    public void Store_TriggerConditionWithoutAction_Stores() {
        // -- F3: Page Content defaults TriggerConditionID to 1 (Always); a condition with no action never changes the html
        var facts = storableRender();
        facts.pageChain = new List<PageCachePageFacts> { new PageCachePageFacts { id = 10, triggerConditionId = 1 }, new PageCachePageFacts { id = 5, triggerConditionId = 2 } };
        PageCacheStoreDecision decision = PageCachePolicy.getStoreDecision(facts);
        Assert.IsTrue(decision.store, string.Join("; ", decision.reasons));
    }
    //
    [TestMethod]
    public void Store_ActionWithoutCondition_Stores() {
        // -- F3: actions without a condition never run (PageManagerController only runs triggers when TriggerConditionID is not 0)
        var facts = storableRender();
        facts.pageChain = new List<PageCachePageFacts> { new PageCachePageFacts { id = 10, triggerConditionId = 0, triggerSendSystemEmailId = 3 } };
        Assert.IsTrue(PageCachePolicy.getStoreDecision(facts).store);
    }
    //
    [TestMethod]
    public void Store_HitNotification_NoStore() {
        var facts = storableRender();
        facts.pageChain = new List<PageCachePageFacts> { new PageCachePageFacts { id = 10, allowHitNotification = true, contactMemberId = 7 } };
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_HitNotificationWithoutContact_Stored() {
        var facts = storableRender();
        facts.pageChain = new List<PageCachePageFacts> { new PageCachePageFacts { id = 10, allowHitNotification = true, contactMemberId = 0 } };
        Assert.IsTrue(PageCachePolicy.getStoreDecision(facts).store);
    }
    //
    [TestMethod]
    public void Store_NoPageChain_NoStore() {
        var facts = storableRender();
        facts.pageChain = new List<PageCachePageFacts>();
        assertNoStore(facts);
    }
    //
    [TestMethod]
    public void Store_ReportsAllReasons() {
        var facts = storableRender();
        facts.errorCount = 2;
        facts.redirectCalled = true;
        facts.requestHost = "EXAMPLE.com";
        PageCacheStoreDecision decision = PageCachePolicy.getStoreDecision(facts);
        Assert.IsFalse(decision.store);
        Assert.AreEqual(3, decision.reasons.Count, string.Join("; ", decision.reasons));
    }
    //
    //====================================================================================================
    // -- key
    //
    [TestMethod]
    public void Key_Format() {
        Assert.AreEqual("pagecache/v1/https/example.com//about/m0", PageCachePolicy.getCacheKey(true, "example.com", "/about", false));
        Assert.AreEqual("pagecache/v1/http/example.com//about/m1", PageCachePolicy.getCacheKey(false, "example.com", "/about", true));
    }
    //
    [TestMethod]
    public void Key_PathCaseKept() {
        Assert.AreNotEqual(
            PageCachePolicy.getCacheKey(true, "example.com", "/about", false),
            PageCachePolicy.getCacheKey(true, "example.com", "/About", false));
    }
    //
    [TestMethod]
    public void Key_SchemeHostMobileVary() {
        string baseKey = PageCachePolicy.getCacheKey(true, "example.com", "/about", false);
        Assert.AreNotEqual(baseKey, PageCachePolicy.getCacheKey(false, "example.com", "/about", false), "scheme");
        Assert.AreNotEqual(baseKey, PageCachePolicy.getCacheKey(true, "www.example.com", "/about", false), "host");
        Assert.AreNotEqual(baseKey, PageCachePolicy.getCacheKey(true, "example.com", "/about", true), "mobile");
        Assert.AreNotEqual(baseKey, PageCachePolicy.getCacheKey(true, "example.com", "/about/", false), "trailing slash");
    }
    //
    [TestMethod]
    public void Key_HostLowerCased() {
        Assert.AreEqual(
            PageCachePolicy.getCacheKey(true, "example.com", "/", false),
            PageCachePolicy.getCacheKey(true, "Example.COM", "/", false));
    }
    //
    [TestMethod]
    public void Key_EmptyPathIsRoot() {
        Assert.AreEqual(
            PageCachePolicy.getCacheKey(true, "example.com", "/", false),
            PageCachePolicy.getCacheKey(true, "example.com", "", false));
    }
    //
    [TestMethod]
    public void Key_IsBareName() {
        // -- the cache adds the app prefix itself; the key must not carry one
        Assert.IsTrue(PageCachePolicy.getCacheKey(true, "example.com", "/", false).StartsWith("pagecache/"));
        Assert.AreEqual("pagecache/epoch", PageCachePolicy.epochCacheKey);
    }
    //
    //====================================================================================================
    // -- helpers
    //
    [TestMethod]
    public void SplitList_TrimsAndDropsEmpty() {
        CollectionAssert.AreEqual(new List<string> { "a", "b" }, PageCachePolicy.splitList(" a, ,b,"));
        Assert.AreEqual(0, PageCachePolicy.splitList(null).Count);
    }
    //
    [TestMethod]
    public void Defaults() {
        Assert.AreEqual(300, PageCachePolicy.defaultTtlSeconds);
        Assert.AreEqual(512, PageCachePolicy.defaultMaxKb);
        Assert.IsTrue(PageCachePolicy.splitList(PageCachePolicy.defaultIgnoreQueryKeys).Contains("gclid"));
    }
}
