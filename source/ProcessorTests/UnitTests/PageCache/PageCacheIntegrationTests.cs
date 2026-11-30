using Contensive.Models.Db;
using Contensive.Processor.Controllers;
using Contensive.Processor.Models;
using Contensive.Processor.Models.Domain;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using static Contensive.Processor.Tests.TestConstants;

namespace Contensive.Processor.Tests.UnitTests.PageCache;
//
//====================================================================================================
/// <summary>
/// Page cache steps 4, 7-11 wired into RouteController and CoreController.dispose. Integration tests: need the "test" app
/// with a cache tier enabled (memory, file or Redis); without one they are inconclusive.
/// Each test builds its own domain, landing page and alias page, and one request is one CPClass, as on a web server.
/// The page-manager dependencies installed on the test site (JQuery, Bootstrap, Font Awesome, from other collections) are flagged
/// pageCacheSafe for the test and restored after it (P5 is a separate job).
/// </summary>
[TestClass()]
public class PageCacheIntegrationTests {
    //
    private const string chromeUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36";
    private const string landingMarker = "pagecache-landing-marker";
    private const string aliasMarker = "pagecache-alias-marker";
    /// <summary>Constants.rnCookieDetect (internal to Processor)</summary>
    private const string cookieDetectRequestName = "f92vo2a8d";
    //
    //====================================================================================================
    /// <summary>
    /// One test site: a domain (exact lower-case host), its landing page, an alias page with a flagged widget.
    /// </summary>
    private sealed class Fixture : IDisposable {
        public readonly string host;
        public readonly string aliasName;
        public PageContentModel landingPage;
        public PageContentModel aliasPage;
        public DomainModel domain;
        public AddonModel flaggedWidget;
        public LinkAliasModel linkAlias;
        private readonly List<int> deleteAddonIds = new();
        private readonly List<int> deletePageIds = new();
        private readonly List<int> deletePersonIds = new();
        private readonly Dictionary<int, bool> restoreFlags = new();
        private readonly Dictionary<string, string> restoreSiteProperties = new(StringComparer.OrdinalIgnoreCase);
        public bool cacheEnabled;
        /// <summary>S4 m4 (D8): remote cache with a local tier (memory, or file since F2) refuses mode on</summary>
        public bool memoryTierWithRemote;
        //
        public Fixture(string mode) {
            int rnd = new Random().Next(100000, 999999);
            host = $"pagecache{rnd}.example.test";
            aliasName = $"pagecache-alias-{rnd}";
            using CPClass cp = new(testAppName);
            cacheEnabled = cp.ServerConfig.enableLocalFileCache || cp.ServerConfig.enableLocalMemoryCache || cp.ServerConfig.enableRemoteCache;
            memoryTierWithRemote = cp.ServerConfig.enableRemoteCache && (cp.ServerConfig.enableLocalMemoryCache || cp.ServerConfig.enableLocalFileCache);
            setSiteProperty(cp, PageCacheControllerNames.mode, mode);
            setSiteProperty(cp, "anonymousUserResponseID", "0");
            setSiteProperty(cp, "ALLOW HTML MINIFY", "false");
            setSiteProperty(cp, "Page Alias Redirect Method", "2");
            //
            AddonCollectionModel baseCollection = DbBaseModel.create<AddonCollectionModel>(cp, Constants.baseCollectionGuid);
            flaggedWidget = DbBaseModel.addDefault<AddonModel>(cp);
            flaggedWidget.name = $"PageCache flagged widget {rnd}";
            flaggedWidget.dotNetClass = "Contensive.Processor.Addons.TestAddon";
            flaggedWidget.collectionId = baseCollection.id;
            flaggedWidget.pageCacheSafe = true;
            flaggedWidget.save(cp);
            deleteAddonIds.Add(flaggedWidget.id);
            //
            landingPage = addPage(cp, $"pagecache landing {rnd}", $"<p>{landingMarker}</p>", new List<AddonModel> { flaggedWidget });
            aliasPage = addPage(cp, aliasName, $"<p>{aliasMarker}</p>", new List<AddonModel> { flaggedWidget });
            linkAlias = DbBaseModel.addDefault<LinkAliasModel>(cp);
            linkAlias.name = aliasName;
            linkAlias.pageId = aliasPage.id;
            linkAlias.save(cp);
            //
            domain = DbBaseModel.addDefault<DomainModel>(cp);
            domain.name = host;
            domain.typeId = 1;
            domain.rootPageId = landingPage.id;
            domain.forwardUrl = "";
            domain.forwardDomainId = 0;
            domain.defaultRouteId = 0;
            domain.save(cp);
            cp.core.routeMapRebuild();
            cp.Cache.InvalidateAll();
        }
        //
        /// <summary>
        /// F3: pages render their addonList, not copyfilename (unless the site property "PageController Render Legacy Copy" is set),
        /// so the copy goes into a flagged copy widget (an addon whose Copy field is the html), first on the page. Addon copy is
        /// rendered with content commands, so {% user "name" %} still runs. copyfilename is kept for legacy-copy sites.
        /// </summary>
        public PageContentModel addPage(CPClass cp, string name, string copy, List<AddonModel> widgets) {
            AddonModel copyWidget = addAddon(cp, $"PageCache copy widget {name}", "", true);
            copyWidget.copy = copy;
            copyWidget.save(cp);
            PageContentModel page = DbBaseModel.addDefault<PageContentModel>(cp);
            page.name = name;
            page.copyfilename.content = copy;
            var addonList = new List<AddonListItemModel> {
                new AddonListItemModel { designBlockTypeGuid = copyWidget.ccguid, designBlockTypeName = copyWidget.name }
            };
            foreach (AddonModel widget in widgets) {
                addonList.Add(new AddonListItemModel { designBlockTypeGuid = widget.ccguid, designBlockTypeName = widget.name });
            }
            page.addonList = cp.JSON.Serialize(addonList);
            page.save(cp);
            deletePageIds.Add(page.id);
            return page;
        }
        //
        public AddonModel addAddon(CPClass cp, string name, string dotNetClass, bool pageCacheSafe) {
            AddonCollectionModel baseCollection = DbBaseModel.create<AddonCollectionModel>(cp, Constants.baseCollectionGuid);
            AddonModel addon = DbBaseModel.addDefault<AddonModel>(cp);
            addon.name = $"{name} {new Random().Next()}";
            addon.dotNetClass = dotNetClass;
            addon.collectionId = baseCollection.id;
            addon.pageCacheSafe = pageCacheSafe;
            addon.save(cp);
            deleteAddonIds.Add(addon.id);
            return addon;
        }
        //
        public PersonModel addPerson(CPClass cp, int personTypeId, bool admin) {
            PersonModel person = DbBaseModel.addDefault<PersonModel>(cp);
            person.name = $"pagecache person {new Random().Next()}";
            person.personTypeId = personTypeId;
            person.admin = admin;
            person.save(cp);
            deletePersonIds.Add(person.id);
            return person;
        }
        //
        public void setSiteProperty(CPClass cp, string name, string value) {
            if (!restoreSiteProperties.ContainsKey(name)) { restoreSiteProperties[name] = cp.Site.GetText(name); }
            cp.Site.SetProperty(name, value);
        }
        //
        /// <summary>
        /// Render the page once (in mode on) and flag every unflagged addon the page manager ran that this test did not create
        /// (the dependencies from other collections), so a plain page can be stored on the test site. Restored in Dispose.
        /// </summary>
        public void flagPageManagerDependencies(string path) => flagPageManagerDependencies(path, true);
        //
        /// <summary>
        /// F3: with requireCleanRender, a detector that fires inside an addon from another collection (not core, not created by this
        /// test) makes the test inconclusive: such an addon reads per-request data on every plain page of this app, so nothing can
        /// be stored here until it is reviewed (P5). The message names the addons. Tests that expect a block anyway pass false.
        /// </summary>
        public void flagPageManagerDependencies(string path, bool requireCleanRender) {
            var siteAddonReasons = new List<string>();
            using (CPClass cp = new(testAppName, request(path))) {
                cp.executeRoute();
                AddonCollectionModel baseCollection = DbBaseModel.create<AddonCollectionModel>(cp, Constants.baseCollectionGuid);
                foreach (string reason in cp.core.doc.pageCacheBlockReasons) {
                    Match match = Regex.Match(reason, @" in addon \[(\d+)\]$");
                    if (!match.Success) { continue; }
                    int reasonAddonId = int.Parse(match.Groups[1].Value);
                    if (deleteAddonIds.Contains(reasonAddonId)) { continue; }
                    AddonModel reasonAddon = DbBaseModel.create<AddonModel>(cp, reasonAddonId);
                    if (reasonAddon == null || reasonAddon.collectionId == (baseCollection?.id ?? -1)) { continue; }
                    AddonCollectionModel reasonCollection = DbBaseModel.create<AddonCollectionModel>(cp, reasonAddon.collectionId);
                    siteAddonReasons.Add($"{reason} = '{reasonAddon.name}' (collection '{reasonCollection?.name ?? reasonAddon.collectionId.ToString()}')");
                }
                foreach (int addonId in cp.core.doc.pageCacheAddonIds) {
                    if (deleteAddonIds.Contains(addonId) || restoreFlags.ContainsKey(addonId)) { continue; }
                    AddonModel addon = DbBaseModel.create<AddonModel>(cp, addonId);
                    if (addon == null || addon.pageCacheSafe) { continue; }
                    restoreFlags[addonId] = addon.pageCacheSafe;
                    addon.pageCacheSafe = true;
                    addon.save(cp);
                }
            }
            using (CPClass cp = new(testAppName)) {
                cp.core.cacheRuntime.clear();
                cp.Cache.InvalidateAll();
            }
            if (requireCleanRender && siteAddonReasons.Count > 0) {
                Assert.Inconclusive($"addons from other collections on this app read per-request data on a plain page, so this app can store nothing until they are reviewed (P5). Disable them on the test app to run this test: {string.Join("; ", siteAddonReasons)}");
            }
        }
        //
        public HttpContextModel request(string rawUrl) => request(rawUrl, host, 80, "GET", false);
        //
        /// <summary>
        /// F3: a request for a test that logs in or recognizes a person. A cookie-less request with a remote IP is a fingerprinted
        /// session (SessionController), and AuthController refuses to recognize or authenticate on it, so this request has no REMOTE_ADDR,
        /// like a browser session that will hold the visit cookie.
        /// </summary>
        public HttpContextModel loginRequest(string rawUrl, string method) {
            HttpContextModel context = request(rawUrl, host, 80, method, false);
            context.Request.ServerVariables.Remove("REMOTE_ADDR");
            return context;
        }
        //
        /// <summary>iisStyleQuery true: the parsed QueryString drops segments without a name (/a?junk, /a?=x), like IIS and ASP.NET</summary>
        public HttpContextModel request(string rawUrl, bool iisStyleQuery) => request(rawUrl, host, 80, "GET", iisStyleQuery);
        //
        public HttpContextModel request(string rawUrl, string serverName, int port, string method) => request(rawUrl, serverName, port, method, false);
        //
        public HttpContextModel request(string rawUrl, string serverName, int port, string method, bool iisStyleQuery) {
            var context = new HttpContextModel();
            context.Request.RawUrl = rawUrl;
            context.Request.ServerVariables.Add("SERVER_NAME", serverName);
            context.Request.ServerVariables.Add("REQUEST_METHOD", method);
            context.Request.ServerVariables.Add("HTTP_USER_AGENT", chromeUserAgent);
            context.Request.ServerVariables.Add("REMOTE_ADDR", "203.0.113.10");
            context.Request.Url = new HttpContentRequestUrl { AbsoluteUri = $"http://{serverName}{rawUrl}", Port = port };
            int q = rawUrl.IndexOf('?');
            if (q >= 0) {
                foreach (string pair in rawUrl.Substring(q + 1).Split('&')) {
                    string[] nv = pair.Split('=');
                    if (iisStyleQuery && nv.Length < 2) { continue; }
                    if (nv[0].Length > 0) { context.Request.QueryString[nv[0]] = nv.Length > 1 ? nv[1] : ""; }
                }
            }
            return context;
        }
        //
        public string cacheKey(string path) => PageCachePolicy.getCacheKey(false, host, path, false);
        //
        public string storedEntryJson(CPClass cp, string path) => cp.core.cache.getText(cacheKey(path));
        //
        public PageCacheEntry storedEntry(CPClass cp, string path) {
            string json = storedEntryJson(cp, path);
            return string.IsNullOrEmpty(json) ? null : PageCacheEngine.deserializeEntry(json);
        }
        //
        public void Dispose() {
            using CPClass cp = new(testAppName);
            foreach (var kvp in restoreFlags) {
                AddonModel addon = DbBaseModel.create<AddonModel>(cp, kvp.Key);
                if (addon == null) { continue; }
                addon.pageCacheSafe = kvp.Value;
                addon.save(cp);
            }
            foreach (var kvp in restoreSiteProperties) { cp.Site.SetProperty(kvp.Key, kvp.Value); }
            if (linkAlias != null) { DbBaseModel.delete<LinkAliasModel>(cp, linkAlias.id); }
            if (domain != null) { DbBaseModel.delete<DomainModel>(cp, domain.id); }
            foreach (int id in deletePageIds) { DbBaseModel.delete<PageContentModel>(cp, id); }
            foreach (int id in deleteAddonIds) { DbBaseModel.delete<AddonModel>(cp, id); }
            foreach (int id in deletePersonIds) { DbBaseModel.delete<PersonModel>(cp, id); }
            cp.core.routeMapRebuild();
            cp.core.cacheRuntime.clear();
            cp.Cache.InvalidateAll();
        }
    }
    //
    /// <summary>site property names (PageCacheController is internal to Processor)</summary>
    private static class PageCacheControllerNames {
        public const string mode = "Page Cache Mode";
    }
    //
    private static Fixture newFixture(string mode) {
        var fixture = new Fixture(mode);
        if (!fixture.cacheEnabled) {
            fixture.Dispose();
            Assert.Inconclusive("the test app has no cache tier enabled");
        }
        if (mode == "on" && fixture.memoryTierWithRemote) {
            fixture.Dispose();
            Assert.Inconclusive("the test app has enableRemoteCache with a local memory or file cache, which refuses mode on (D8); see MemoryTierWithRemote_OnRefused");
        }
        return fixture;
    }
    //
    /// <summary>
    /// F3: the profiler is null unless serverConfig.enableRenderProfiler is on. Its log json and comment read only core.doc, so a
    /// profiler attached after the render reports the page cache outcome the same way.
    /// </summary>
    private static RenderProfilerController profiler(CPClass cp) => cp.core.profiler ??= new RenderProfilerController();
    //
    private static string reasons(CPClass cp) => $"block reasons [{cp.core.doc.pageCacheBlockReason}], addons [{string.Join(",", cp.core.doc.pageCacheAddonIds)}]";
    //
    //====================================================================================================
    // -- step 11: second Guest GET served from cache; Contact and authenticated get the dynamic page
    //
    [TestMethod]
    public void SecondGuestGet_ServedFromCache() {
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path);
        string firstBody;
        using (CPClass cp = new(testAppName, f.request(path))) {
            firstBody = cp.executeRoute();
            Assert.IsFalse(cp.core.doc.pageCacheHit, "first request renders");
            Assert.IsTrue(cp.core.doc.pageCacheCanonicalRoute, "exact alias is canonical");
            Assert.AreEqual("", cp.core.doc.pageCacheBlockReason, $"C4: a plain page with a flagged widget trips no detector. {reasons(cp)}");
            Assert.IsNotNull(f.storedEntry(cp, path), $"stored under a single-prefix bare key. {reasons(cp)}");
        }
        using (CPClass cp = new(testAppName, f.request(path))) {
            string secondBody = cp.executeRoute();
            Assert.IsTrue(cp.core.doc.pageCacheHit, "second request served from cache");
            StringAssert.Contains(secondBody, aliasMarker);
            Assert.AreEqual(f.aliasPage.id, cp.core.doc.pageController.page.id, "viewing record gets the page id on a hit");
            Assert.AreEqual(0, cp.core.doc.pageCacheAddonIds.Count, "no addon ran on the hit");
        }
        StringAssert.Contains(firstBody, aliasMarker);
    }
    //
    [TestMethod]
    public void Contact_GetsDynamicPage() {
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path);
        using (CPClass cp = new(testAppName, f.request(path))) { cp.executeRoute(); }
        using (CPClass cp = new(testAppName, f.loginRequest(path, "GET"))) {
            PersonModel contact = f.addPerson(cp, (int)PersonTypeEnum.Contact, false);
            Assert.IsTrue(cp.User.Recognize(contact.id), "recognize (a fingerprinted session cannot recognize)");
            Assert.IsFalse(cp.User.IsAuthenticated);
            string body = cp.executeRoute();
            Assert.IsFalse(cp.core.doc.pageCacheHit, "a Contact is never served from the cache");
            Assert.IsFalse(cp.core.doc.pageCacheArmed);
            StringAssert.Contains(body, aliasMarker);
        }
    }
    //
    [TestMethod]
    public void Authenticated_GetsDynamicPage() {
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path);
        using (CPClass cp = new(testAppName, f.request(path))) { cp.executeRoute(); }
        using (CPClass cp = new(testAppName, f.loginRequest(path, "GET"))) {
            PersonModel member = f.addPerson(cp, (int)PersonTypeEnum.Contact, false);
            Assert.IsTrue(cp.User.LoginByID(member.id), "login (a fingerprinted session cannot log in)");
            Assert.IsTrue(cp.User.IsAuthenticated);
            cp.executeRoute();
            Assert.IsFalse(cp.core.doc.pageCacheHit, "an authenticated visitor is never served from the cache");
        }
    }
    //
    [TestMethod]
    public void DetectorsNotArmedBeforeLookup() {
        // -- reads before the lookup (session, OnNewVisit, here a direct read) do not block storing
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path);
        using (CPClass cp = new(testAppName, f.request(path))) {
            _ = cp.User.Name;
            _ = cp.Visit.Id;
            _ = cp.Request.Cookie("anything");
            cp.Doc.BlockPageCache("before the lookup");
            cp.executeRoute();
            Assert.AreEqual("", cp.core.doc.pageCacheBlockReason);
            Assert.IsNotNull(f.storedEntry(cp, path));
        }
    }
    //
    //====================================================================================================
    // -- step 8: cookie test
    //
    [TestMethod]
    public void CookieTest_InjectedPerResponse_NeverInStoredBody() {
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path);
        string missBody;
        using (CPClass cp = new(testAppName, f.request(path))) {
            missBody = cp.executeRoute();
            Assert.AreEqual(1, cp.core.session.visit.pageVisits);
            Assert.IsTrue(cp.core.doc.pageCacheCookieTestSkipped, "left out of the render");
            PageCacheEntry stored = f.storedEntry(cp, path);
            Assert.IsNotNull(stored, reasons(cp));
            Assert.IsFalse(stored.html.Contains(cookieDetectRequestName), "the stored body has no cookie test");
        }
        StringAssert.Contains(missBody, cookieDetectRequestName, "the live miss response has the cookie test");
        string hitBody;
        using (CPClass cp = new(testAppName, f.request(path))) {
            hitBody = cp.executeRoute();
            Assert.IsTrue(cp.core.doc.pageCacheHit);
            StringAssert.Contains(hitBody, cookieDetectRequestName, "the hit for a new visit has the cookie test");
        }
        Assert.AreNotEqual(missBody, hitBody, "each visit gets its own token");
        using (CPClass cp = new(testAppName, f.request(path))) {
            Assert.IsFalse(f.storedEntry(cp, path).html.Contains(cookieDetectRequestName), "still clean after the hit (C5)");
        }
    }
    //
    [TestMethod]
    public void CookieTest_SessionCookiesDisabled_NotInjected() {
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path);
        using (CPClass cp = new(testAppName)) { f.setSiteProperty(cp, "disableSessionCookies", "true"); }
        using (CPClass cp = new(testAppName, f.request(path))) { cp.executeRoute(); }
        using (CPClass cp = new(testAppName, f.request(path))) {
            string body = cp.executeRoute();
            Assert.IsTrue(cp.core.doc.pageCacheHit);
            Assert.IsFalse(body.Contains(cookieDetectRequestName));
        }
    }
    //
    //====================================================================================================
    // -- step 4: header bid (B1)
    //
    [TestMethod]
    public void HeaderBid_OnMode_RendersLandingPage_StoresLandingPage() {
        using Fixture f = newFixture("on");
        f.flagPageManagerDependencies("/");
        using (CPClass cp = new(testAppName)) { cp.Cache.InvalidateAll(); }
        HttpContextModel context = f.request("/");
        context.Request.Headers["bid"] = f.aliasPage.id.ToString();
        using (CPClass cp = new(testAppName, context)) {
            string body = cp.executeRoute();
            StringAssert.Contains(body, landingMarker, "the header bid is stripped, the landing page renders");
            Assert.IsFalse(body.Contains(aliasMarker));
            PageCacheEntry stored = f.storedEntry(cp, "/");
            Assert.IsNotNull(stored, reasons(cp));
            Assert.AreEqual(f.landingPage.id, stored.pageId, "the stored entry for / is the landing page");
        }
    }
    //
    [TestMethod]
    public void HeaderBid_ObserveMode_RecordsReason_StoresNothing() {
        using Fixture f = newFixture("observe");
        HttpContextModel context = f.request("/");
        context.Request.Headers["bid"] = f.aliasPage.id.ToString();
        using (CPClass cp = new(testAppName, context)) {
            string body = cp.executeRoute();
            StringAssert.Contains(body, aliasMarker, "observe changes nothing: the header still selects the page, as today");
            StringAssert.Contains(cp.core.doc.pageCacheBlockReason, "header-sourced doc property bid");
            Assert.AreEqual("", f.storedEntryJson(cp, "/"), "observe never stores");
            Assert.IsFalse(cp.core.doc.pageCacheHit);
            Assert.AreEqual(f.aliasPage.id.ToString(), cp.Doc.GetText("bid"), "observe never strips");
        }
    }
    //
    [TestMethod]
    public void QueryBid_IneligibleRequest_StillOverrides() {
        using Fixture f = newFixture("on");
        using (CPClass cp = new(testAppName, f.request($"/?bid={f.aliasPage.id}"))) {
            string body = cp.executeRoute();
            StringAssert.Contains(body, aliasMarker, "query bid works as today");
            Assert.IsFalse(cp.core.doc.pageCacheArmed);
            Assert.AreEqual("", f.storedEntryJson(cp, "/"));
        }
    }
    //
    [TestMethod]
    public void IneligibleRequest_HeaderDocPropertiesKept() {
        // -- only eligible requests are stripped; here the request is ineligible (unknown query key), like a remote method request
        using Fixture f = newFixture("on");
        HttpContextModel context = f.request("/?other=1");
        context.Request.Headers["x-pagecache-test"] = "kept";
        using (CPClass cp = new(testAppName, context)) {
            cp.executeRoute();
            Assert.AreEqual("kept", cp.Doc.GetText("x-pagecache-test"));
        }
    }
    //
    //====================================================================================================
    // -- step 10: canonical route (S0 C2) and landing page
    //
    [TestMethod]
    public void RedirectMethod0_WrongCaseAndExtraSegment_RenderedNotStored() {
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path);
        using (CPClass cp = new(testAppName)) { f.setSiteProperty(cp, "Page Alias Redirect Method", "0"); }
        foreach (string variant in new[] { $"/{f.aliasName.ToUpperInvariant()}", $"/{f.aliasName}/", $"/{f.aliasName}/x1", $"/{f.aliasName}/x2" }) {
            using CPClass cp = new(testAppName, f.request(variant));
            string body = cp.executeRoute();
            StringAssert.Contains(body, aliasMarker, $"{variant} rendered at 200");
            Assert.IsTrue(string.IsNullOrEmpty(cp.core.webServer.httpContext.Response.redirectUrl), $"{variant} not redirected with method 0");
            Assert.IsFalse(cp.core.doc.pageCacheCanonicalRoute, $"{variant} is not canonical");
            Assert.AreEqual("", f.storedEntryJson(cp, variant), $"{variant} not stored");
        }
        using (CPClass cp = new(testAppName, f.request(path))) {
            cp.executeRoute();
            Assert.IsTrue(cp.core.doc.pageCacheCanonicalRoute);
            Assert.IsNotNull(f.storedEntry(cp, path), $"exact alias stored. {reasons(cp)}");
        }
    }
    //
    [TestMethod]
    public void DefaultRedirectMethod_WrongCase_StillRedirects_NotStored() {
        using Fixture f = newFixture("on");
        string variant = $"/{f.aliasName.ToUpperInvariant()}";
        using (CPClass cp = new(testAppName, f.request(variant))) {
            cp.executeRoute();
            Assert.IsFalse(string.IsNullOrEmpty(cp.core.webServer.httpContext.Response.redirectUrl), "wrong case redirects as today");
            Assert.AreEqual("", f.storedEntryJson(cp, variant));
        }
    }
    //
    [TestMethod]
    public void UnknownPath_LandingPageRendered_NotStored() {
        using Fixture f = newFixture("on");
        f.flagPageManagerDependencies("/");
        using (CPClass cp = new(testAppName, f.request("/x1-pagecache-unknown"))) {
            string body = cp.executeRoute();
            StringAssert.Contains(body, landingMarker);
            Assert.AreEqual("", f.storedEntryJson(cp, "/x1-pagecache-unknown"), "unknown paths are never stored (M2)");
        }
        using (CPClass cp = new(testAppName, f.request("/"))) {
            cp.executeRoute();
            Assert.IsNotNull(f.storedEntry(cp, "/"), $"/ is stored as the landing page. {reasons(cp)}");
        }
    }
    //
    //====================================================================================================
    // -- S0 C3 at the wiring level: host case and port
    //
    [TestMethod]
    public void HostCaseOrPort_ServedNeverStored() {
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path, false);
        using (CPClass cp = new(testAppName, f.request(path, f.host.ToUpperInvariant(), 80, "GET"))) {
            string body = cp.executeRoute();
            StringAssert.Contains(body, aliasMarker, "the domain lookup is case-insensitive, the page renders");
            Assert.AreEqual("", f.storedEntryJson(cp, path), "a non-exact host is never stored");
        }
        using (CPClass cp = new(testAppName, f.request(path, f.host, 8080, "GET"))) {
            cp.executeRoute();
            Assert.AreEqual("", f.storedEntryJson(cp, path), "a non-default port is never stored");
        }
    }
    //
    //====================================================================================================
    // -- query allowlist (M3)
    //
    [TestMethod]
    public void AllowlistedQueryKey_ServedFromCleanEntry_NeverStored() {
        using Fixture f = newFixture("on");
        f.flagPageManagerDependencies("/");
        using (CPClass cp = new(testAppName)) { cp.Cache.InvalidateAll(); }
        using (CPClass cp = new(testAppName, f.request("/?gclid=x"))) {
            cp.executeRoute();
            Assert.IsFalse(cp.core.doc.pageCacheHit);
            Assert.AreEqual("", f.storedEntryJson(cp, "/"), "a request with an allowlisted key is never stored");
        }
        using (CPClass cp = new(testAppName, f.request("/"))) { cp.executeRoute(); }
        using (CPClass cp = new(testAppName, f.request("/?gclid=x"))) {
            cp.executeRoute();
            Assert.IsTrue(cp.core.doc.pageCacheHit, "served from the clean / entry");
        }
    }
    //
    //====================================================================================================
    // -- step 9: detectors
    //
    [TestMethod]
    public void UserContentCommand_NotStored() {
        using Fixture f = newFixture("on");
        PageContentModel page;
        using (CPClass cp = new(testAppName)) {
            page = f.addPage(cp, $"{f.aliasName}-user", "<p>Hello {% user \"name\" %}</p>", new List<AddonModel> { f.flaggedWidget });
            f.domain.rootPageId = page.id;
            f.domain.save(cp);
            cp.Cache.InvalidateAll();
        }
        f.flagPageManagerDependencies("/", false);
        using (CPClass cp = new(testAppName, f.request("/"))) {
            cp.executeRoute();
            StringAssert.Contains(cp.core.doc.pageCacheBlockReason, "user property read [name]");
            Assert.AreEqual("", f.storedEntryJson(cp, "/"));
        }
    }
    //
    [TestMethod]
    public void CsrfForm_NotStored() {
        using Fixture f = newFixture("on");
        using (CPClass cp = new(testAppName)) {
            AddonModel loginForm = DbBaseModel.createByUniqueName<AddonModel>(cp, "Login Form");
            if (loginForm == null) { Assert.Inconclusive("Login Form addon not installed"); }
            PageContentModel page = f.addPage(cp, $"{f.aliasName}-csrf", "<p>login</p>", new List<AddonModel> { loginForm });
            f.domain.rootPageId = page.id;
            f.domain.save(cp);
            cp.Cache.InvalidateAll();
        }
        using (CPClass cp = new(testAppName, f.request("/"))) {
            cp.executeRoute();
            StringAssert.Contains(cp.core.doc.pageCacheBlockReason, "csrf token issued");
            Assert.AreEqual("", f.storedEntryJson(cp, "/"));
        }
    }
    //
    [TestMethod]
    public void ReExecutedOnNewVisitAddon_Unflagged_NotStored() {
        // -- S0 C1: an unflagged addon that ran as OnNewVisit before the lookup and runs again in the render must block storing
        using Fixture f = newFixture("on");
        AddonModel unflagged;
        using (CPClass cp = new(testAppName)) {
            unflagged = f.addAddon(cp, "PageCache unflagged OnNewVisit", "Contensive.Processor.Addons.TestAddon", false);
            unflagged.onNewVisitEvent = true;
            unflagged.save(cp);
            PageContentModel page = f.addPage(cp, $"{f.aliasName}-c1", "<p>c1</p>", new List<AddonModel> { f.flaggedWidget, unflagged });
            f.domain.rootPageId = page.id;
            f.domain.save(cp);
            cp.core.cacheRuntime.clear();
            cp.Cache.InvalidateAll();
        }
        f.flagPageManagerDependencies("/", false);
        using (CPClass cp = new(testAppName, f.request("/"))) {
            cp.executeRoute();
            Assert.IsTrue(cp.core.doc.pageCacheAddonIds.Contains(unflagged.id), "recorded again during the render");
            Assert.AreEqual("", f.storedEntryJson(cp, "/"), "not stored");
        }
    }
    //
    /// <summary>
    /// S5 gap 2: the landing page gets the flagged widget plus a flagged test addon; the render must not be stored, with the given block reason.
    /// </summary>
    private static void assertFlaggedAddonBlocksStore(string addonName, string dotNetClass, string expectedReason) {
        using Fixture f = newFixture("on");
        using (CPClass cp = new(testAppName)) {
            AddonModel addon = f.addAddon(cp, addonName, dotNetClass, true);
            PageContentModel page = f.addPage(cp, $"{f.aliasName}-detector", "<p>detector</p>", new List<AddonModel> { f.flaggedWidget, addon });
            f.domain.rootPageId = page.id;
            f.domain.save(cp);
            cp.core.cacheRuntime.clear();
            cp.Cache.InvalidateAll();
        }
        f.flagPageManagerDependencies("/", false);
        using (CPClass cp = new(testAppName, f.request("/"))) {
            cp.executeRoute();
            StringAssert.Contains(cp.core.doc.pageCacheBlockReason, expectedReason, reasons(cp));
            Assert.AreEqual("not-stored", cp.core.doc.pageCacheOutcome, reasons(cp));
            Assert.AreEqual("", f.storedEntryJson(cp, "/"), "not stored");
        }
    }
    //
    [TestMethod]
    public void FlaggedAddonReadingRequestCookie_NotStored() {
        assertFlaggedAddonBlocksStore("PageCache flagged cookie read", "Contensive.Processor.Addons.TestPageCacheCookieReadAddon", "cp.Request.Cookie read [cart]");
    }
    //
    [TestMethod]
    public void FlaggedAddonCallingBlockPageCache_NotStored() {
        assertFlaggedAddonBlocksStore("PageCache flagged block", "Contensive.Processor.Addons.TestPageCacheBlockAddon", "cp.Doc.BlockPageCache [x]");
    }
    //
    [TestMethod]
    public void FlaggedAddonSettingResponseCookie_NotStored() {
        assertFlaggedAddonBlocksStore("PageCache flagged set cookie", "Contensive.Processor.Addons.TestPageCacheSetCookieAddon", "response cookie set [pagecachetest]");
    }
    //
    [TestMethod]
    public void OnNewVisitOnlyAddon_Unflagged_AddsVisitHeadTag_NotStored() {
        // -- S4 B1: an unflagged addon that only runs as OnNewVisit (before the lookup, not on the page) adds a head tag with the visit id.
        // -- The first page of the visit is the miss that would be stored, so it must not be stored
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path, false);
        AddonModel onNewVisit;
        using (CPClass cp = new(testAppName)) {
            onNewVisit = f.addAddon(cp, "PageCache unflagged OnNewVisit head tag", "Contensive.Processor.Addons.TestPageCacheVisitHeadTagAddon", false);
            onNewVisit.onNewVisitEvent = true;
            onNewVisit.save(cp);
            cp.core.cacheRuntime.clear();
            cp.Cache.InvalidateAll();
        }
        using (CPClass cp = new(testAppName, f.request(path))) {
            cp.executeRoute();
            Assert.IsTrue(cp.core.doc.pageCacheAddonIds.Contains(onNewVisit.id), $"B1: the OnNewVisit addon counts as executed in this render. {reasons(cp)}");
            Assert.AreEqual("", f.storedEntryJson(cp, path), "not stored");
            Assert.AreEqual("not-stored", cp.core.doc.pageCacheOutcome, "the render was armed and the store decision refused it");
            Assert.IsTrue(cp.core.doc.pageCacheStoreReasons.Contains($"addons not page cache safe [{onNewVisit.id}]"), $"store reasons [{string.Join("; ", cp.core.doc.pageCacheStoreReasons)}]");
        }
    }
    //
    [TestMethod]
    public void FragmentInRawUrl_NotEligible_NotStored() {
        // -- F2 / S4b: an encoded %23 on WebApi reaches RawUrl as '#' while the cache key is cut at it
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path, false);
        using (CPClass cp = new(testAppName, f.request($"{path}#junk"))) {
            cp.executeRoute();
            Assert.IsFalse(cp.core.doc.pageCacheArmed);
            Assert.AreEqual("not-eligible", cp.core.doc.pageCacheOutcome);
            Assert.AreEqual("", f.storedEntryJson(cp, path), "not stored");
        }
    }
    //
    [TestMethod]
    public void RawQueryWithoutName_NotEligible_NotStored() {
        // -- S4 M1: /alias?junk and /alias?=x are dropped by the query parser, but the raw url still reaches addons (LinkSource)
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path, false);
        foreach (string rawUrl in new[] { $"{path}?junk", $"{path}?=x" }) {
            // -- IIS style: the parsed query string has no key for these, so only the raw query can make the request not eligible
            using (CPClass cp = new(testAppName, f.request(rawUrl, true))) {
                Assert.AreEqual(0, cp.core.webServer.httpContext.Request.QueryString.Count, $"parsed query string has no key [{rawUrl}]");
                cp.executeRoute();
                Assert.IsFalse(cp.core.doc.pageCacheArmed, rawUrl);
                Assert.AreEqual("not-eligible", cp.core.doc.pageCacheOutcome, $"not eligible [{rawUrl}]");
                Assert.AreEqual("", f.storedEntryJson(cp, path), $"not stored [{rawUrl}]");
            }
        }
    }
    //
    [TestMethod]
    public void FlaggedAddonReadingRequestPage_NotStored() {
        // -- F2 / S4b: cp.Request.Page is a detector
        assertFlaggedAddonBlocksStore("PageCache flagged Request Page", "Contensive.Processor.Addons.TestPageCacheRequestPageAddon", "cp.Request.Page read");
    }
    //
    [TestMethod]
    public void FlaggedAddonReadingRequestPath_NotStored() {
        // -- F2 / S4b: cp.Request.Path is a detector
        assertFlaggedAddonBlocksStore("PageCache flagged Request Path", "Contensive.Processor.Addons.TestPageCacheRequestPathAddon", "cp.Request.Path read");
    }
    //
    [TestMethod]
    public void FlaggedAddonReadingRequestLink_NotStored() {
        // -- F2 / S4b: cp.Request.Link is a detector
        assertFlaggedAddonBlocksStore("PageCache flagged Request Link", "Contensive.Processor.Addons.TestPageCacheRequestLinkAddon", "cp.Request.Link read");
    }
    //
    [TestMethod]
    public void FlaggedAddonReadingLinkSource_NotStored() {
        // -- S4 M1: cp.Request.LinkSource is a detector
        assertFlaggedAddonBlocksStore("PageCache flagged LinkSource", "Contensive.Processor.Addons.TestPageCacheLinkSourceAddon", "cp.Request.LinkSource read");
    }
    //
    //====================================================================================================
    // -- modes
    //
    [TestMethod]
    public void ObserveMode_NeverServesStoresOrStrips() {
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path);
        using (CPClass cp = new(testAppName, f.request(path))) { cp.executeRoute(); }
        string storedBefore;
        using (CPClass cp = new(testAppName)) {
            storedBefore = f.storedEntryJson(cp, path);
            Assert.AreNotEqual("", storedBefore);
            f.setSiteProperty(cp, PageCacheControllerNames.mode, "observe");
        }
        HttpContextModel context = f.request(path);
        context.Request.Headers["x-pagecache-test"] = "kept";
        using (CPClass cp = new(testAppName, context)) {
            string body = cp.executeRoute();
            Assert.IsFalse(cp.core.doc.pageCacheHit, "observe never serves");
            Assert.AreEqual("kept", cp.Doc.GetText("x-pagecache-test"), "observe never strips");
            Assert.IsFalse(cp.core.doc.pageCacheCookieTestSkipped, "observe leaves the cookie test in the render");
            StringAssert.Contains(body, aliasMarker);
            Assert.AreEqual(storedBefore, f.storedEntryJson(cp, path), "observe never stores");
        }
    }
    //
    [TestMethod]
    public void OffMode_NothingChanges() {
        using Fixture f = newFixture("off");
        string path = $"/{f.aliasName}";
        HttpContextModel context = f.request(path);
        context.Request.Headers["x-pagecache-test"] = "kept";
        using (CPClass cp = new(testAppName, context)) {
            cp.executeRoute();
            Assert.IsFalse(cp.core.doc.pageCacheArmed);
            Assert.IsFalse(cp.core.doc.pageCacheHit);
            Assert.AreEqual(0, cp.core.doc.pageCacheAddonIds.Count, "nothing recorded in mode off");
            Assert.AreEqual("kept", cp.Doc.GetText("x-pagecache-test"));
            Assert.AreEqual("", f.storedEntryJson(cp, path));
        }
    }
    //
    //====================================================================================================
    // -- step 11: epoch bumps
    //
    [TestMethod]
    public void ClearAll_BumpsEpoch_NextRequestMisses() {
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path);
        using (CPClass cp = new(testAppName, f.request(path))) { cp.executeRoute(); }
        string epochBefore;
        using (CPClass cp = new(testAppName)) {
            epochBefore = cp.core.cache.getText(PageCachePolicy.epochCacheKey);
            cp.Cache.ClearAll();
            Assert.AreNotEqual(epochBefore, cp.core.cache.getText(PageCachePolicy.epochCacheKey), "explicit epoch bump (C6)");
        }
        using (CPClass cp = new(testAppName, f.request(path))) {
            cp.executeRoute();
            Assert.IsFalse(cp.core.doc.pageCacheHit);
        }
    }
    //
    [TestMethod]
    public void AuthenticatedAdminPost_BumpsEpochAtDispose() {
        using Fixture f = newFixture("on");
        string epochBefore;
        using (CPClass cp = new(testAppName)) {
            cp.core.cache.storeObject(PageCachePolicy.epochCacheKey, "epoch-before-admin-post");
            epochBefore = cp.core.cache.getText(PageCachePolicy.epochCacheKey);
        }
        Assert.AreEqual("epoch-before-admin-post", epochBefore);
        PersonModel admin;
        using (CPClass cp = new(testAppName)) { admin = f.addPerson(cp, (int)PersonTypeEnum.Contact, true); }
        using (CPClass cp = new(testAppName, f.loginRequest($"/{f.aliasName}", "POST"))) {
            Assert.IsTrue(cp.User.LoginByID(admin.id), "login (a fingerprinted session cannot log in)");
            Assert.IsTrue(cp.core.session.isAuthenticatedAdmin());
            cp.executeRoute();
        }
        using (CPClass cp = new(testAppName)) {
            Assert.AreNotEqual(epochBefore, cp.core.cache.getText(PageCachePolicy.epochCacheKey), "an authenticated admin POST bumps the epoch at the end of the request");
        }
    }
    //
    [TestMethod]
    public void GuestGet_DoesNotBumpEpoch() {
        using Fixture f = newFixture("on");
        using (CPClass cp = new(testAppName)) { cp.core.cache.storeObject(PageCachePolicy.epochCacheKey, "epoch-guest"); }
        using (CPClass cp = new(testAppName, f.request("/?other=1"))) { cp.executeRoute(); }
        using (CPClass cp = new(testAppName)) {
            Assert.AreEqual("epoch-guest", cp.core.cache.getText(PageCachePolicy.epochCacheKey));
        }
    }
    //
    [TestMethod]
    public void CoreInvalidateAll_BumpsEpoch_NextRequestMisses() {
        // -- S4 m3: every core.cache.invalidateAll caller bumps (collection install, build, metadata, tools), not only cp.Cache
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path);
        using (CPClass cp = new(testAppName, f.request(path))) {
            cp.executeRoute();
            Assert.IsNotNull(f.storedEntry(cp, path), reasons(cp));
        }
        using (CPClass cp = new(testAppName)) {
            cp.core.cache.storeObject(PageCachePolicy.epochCacheKey, "epoch-before-invalidate-all");
            cp.core.cache.invalidateAll();
            string epochAfter = cp.core.cache.getText(PageCachePolicy.epochCacheKey);
            Assert.AreNotEqual("", epochAfter, "a new epoch was written after the invalidation");
            Assert.AreNotEqual("epoch-before-invalidate-all", epochAfter);
        }
        using (CPClass cp = new(testAppName, f.request(path))) {
            cp.executeRoute();
            Assert.IsFalse(cp.core.doc.pageCacheHit);
        }
    }
    //
    [TestMethod]
    public void CoreInvalidateAll_ModeOff_NoEpochWrite() {
        // -- S4 m3: the bump inside invalidateAll is mode-guarded. In off the epoch key is only invalidated (empty), never rewritten
        using Fixture f = newFixture("off");
        using (CPClass cp = new(testAppName)) {
            cp.core.cache.storeObject(PageCachePolicy.epochCacheKey, "epoch-before-off");
            cp.core.cache.invalidateAll();
            Assert.AreEqual("", cp.core.cache.getText(PageCachePolicy.epochCacheKey), "no bump in mode off");
        }
    }
    //
    [TestMethod]
    public void MemoryTierWithRemote_OnRefused_NotServedNotStored() {
        // -- S4 m4 (D8): only meaningful on a test app configured with enableRemoteCache and a local memory or file cache
        using Fixture f = new Fixture("on");
        if (!f.memoryTierWithRemote) { Assert.Inconclusive("the test app does not enable the remote cache together with a local memory or file cache"); }
        string path = $"/{f.aliasName}";
        for (int i = 0; i < 2; i++) {
            using (CPClass cp = new(testAppName, f.request(path))) {
                cp.executeRoute();
                Assert.IsFalse(cp.core.doc.pageCacheHit, "never served");
                Assert.IsFalse(cp.core.doc.pageCacheArmed);
                Assert.AreEqual("not-eligible", cp.core.doc.pageCacheOutcome);
                Assert.AreEqual("", f.storedEntryJson(cp, path), "never stored");
            }
        }
    }
    //
    //====================================================================================================
    // -- step 12: observe outcome, admin Clear Page Cache, profiler tagging, aoStatus
    //
    [TestMethod]
    public void ObserveMode_Outcome_WouldStoreThenWouldServe_NothingStored() {
        using Fixture f = newFixture("observe");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path);
        using (CPClass cp = new(testAppName, f.request(path))) {
            cp.executeRoute();
            Assert.AreEqual(PageCacheObserveAggregator.decisionWouldStore, cp.core.doc.pageCacheOutcome, "first request for the key");
            Assert.AreEqual("", f.storedEntryJson(cp, path), "observe never stores");
        }
        using (CPClass cp = new(testAppName, f.request(path))) {
            cp.executeRoute();
            Assert.AreEqual(PageCacheObserveAggregator.decisionWouldServe, cp.core.doc.pageCacheOutcome, "repeat inside the ttl, simulated");
            Assert.IsFalse(cp.core.doc.pageCacheHit, "observe never serves");
            Assert.AreEqual("", f.storedEntryJson(cp, path));
        }
    }
    //
    [TestMethod]
    public void ObserveMode_UnknownRequest_NotEligibleOutcome() {
        using Fixture f = newFixture("observe");
        using (CPClass cp = new(testAppName, f.request("/?not-allowlisted-key=1"))) {
            cp.executeRoute();
            Assert.AreEqual(PageCacheObserveAggregator.decisionNotEligible, cp.core.doc.pageCacheOutcome);
            Assert.IsFalse(profiler(cp).getLogJson(cp.core).Length == 0);
            StringAssert.Contains(profiler(cp).getLogJson(cp.core), "\"pageCache\":\"not-eligible\"");
        }
    }
    //
    [TestMethod]
    public void OffMode_ProfilerJsonHasNoPageCacheFields() {
        using Fixture f = newFixture("off");
        using (CPClass cp = new(testAppName, f.request($"/{f.aliasName}"))) {
            cp.executeRoute();
            string json = profiler(cp).getLogJson(cp.core);
            Assert.IsFalse(json.Contains("pageCache"), json);
        }
    }
    //
    [TestMethod]
    public void OnMode_ProfilerTagsStoredThenHit() {
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path);
        using (CPClass cp = new(testAppName, f.request(path))) {
            cp.executeRoute();
            StringAssert.Contains(profiler(cp).getLogJson(cp.core), "\"pageCache\":\"stored\",\"pageCacheHit\":false");
        }
        using (CPClass cp = new(testAppName, f.request(path))) {
            cp.executeRoute();
            StringAssert.Contains(profiler(cp).getLogJson(cp.core), "\"pageCache\":\"hit\",\"pageCacheHit\":true");
            StringAssert.Contains(profiler(cp).getHtmlComment(cp.core), "pageCache=hit");
        }
    }
    //
    [TestMethod]
    public void ClearPageCacheTool_BumpsEpoch_NextRequestMisses() {
        using Fixture f = newFixture("on");
        string path = $"/{f.aliasName}";
        f.flagPageManagerDependencies(path);
        using (CPClass cp = new(testAppName, f.request(path))) { cp.executeRoute(); }
        PersonModel admin;
        using (CPClass cp = new(testAppName)) { admin = f.addPerson(cp, (int)PersonTypeEnum.Contact, true); }
        string epochBefore;
        using (CPClass cp = new(testAppName)) {
            epochBefore = cp.core.cache.getText(PageCachePolicy.epochCacheKey);
            Assert.AreNotEqual("", epochBefore);
            cp.User.LoginByID(admin.id);
            cp.Doc.SetProperty("button", "Clear Page Cache");
            string html = Contensive.Processor.Addons.Tools.ClearPageCacheToolClass.get(cp.core);
            StringAssert.Contains(html, "The page cache was cleared.");
            Assert.AreNotEqual(epochBefore, cp.core.cache.getText(PageCachePolicy.epochCacheKey), "the tool bumps the epoch");
        }
        using (CPClass cp = new(testAppName, f.request(path))) {
            cp.executeRoute();
            Assert.IsFalse(cp.core.doc.pageCacheHit, "the next request misses");
        }
    }
    //
    [TestMethod]
    public void ClearPageCacheTool_Guest_DoesNotBump() {
        using Fixture f = newFixture("on");
        using (CPClass cp = new(testAppName)) {
            cp.core.cache.storeObject(PageCachePolicy.epochCacheKey, "epoch-tool-guest");
            cp.Doc.SetProperty("button", "Clear Page Cache");
            Contensive.Processor.Addons.Tools.ClearPageCacheToolClass.get(cp.core);
            Assert.AreEqual("epoch-tool-guest", cp.core.cache.getText(PageCachePolicy.epochCacheKey), "not an administrator");
        }
    }
    //
    [TestMethod]
    public void AoStatus_PageCacheActive_FollowsMode() {
        using Fixture f = newFixture("on");
        using (CPClass cp = new(testAppName)) {
            Assert.IsTrue(Contensive.Addons.Status.PerformanceDiagnosticsController.GetPageCacheActive(cp));
            f.setSiteProperty(cp, PageCacheControllerNames.mode, "observe");
            Assert.IsFalse(Contensive.Addons.Status.PerformanceDiagnosticsController.GetPageCacheActive(cp), "observe is not active");
            f.setSiteProperty(cp, PageCacheControllerNames.mode, "off");
            Assert.IsFalse(Contensive.Addons.Status.PerformanceDiagnosticsController.GetPageCacheActive(cp));
        }
    }
}
