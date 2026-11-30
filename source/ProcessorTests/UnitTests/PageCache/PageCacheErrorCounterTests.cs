using Contensive.BaseClasses;
using Contensive.Models.Db;
using Contensive.Processor.Controllers;
using Contensive.Processor.Models;
using Contensive.Processor.Models.Domain;
using Contensive.Processor.Tests.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using static Contensive.Processor.Tests.TestConstants;

namespace Contensive.Processor.Tests.UnitTests.PageCache;
//
//====================================================================================================
/// <summary>
/// Page cache step 6: per-request error counter (core.doc.pageCacheErrorCount) and redirect-called flag
/// (core.doc.pageCacheRedirectCalled). Bookkeeping only. Integration tests: need the "test" app.
/// </summary>
[TestClass()]
public class PageCacheErrorCounterTests {
    //
    //====================================================================================================
    // -- defaults
    //
    [TestMethod]
    public void Counter_NewRequest_IsZeroAndNoRedirect() {
        using CPClass cp = new(testAppName, TestHttpContext.createForRoute("/"));
        Assert.AreEqual(0, cp.core.doc.pageCacheErrorCount);
        Assert.IsFalse(cp.core.doc.pageCacheRedirectCalled);
    }
    //
    //====================================================================================================
    // -- LogController.log
    //
    [TestMethod]
    [DataRow(CPLogBaseClass.LogLevel.Error, 1)]
    [DataRow(CPLogBaseClass.LogLevel.Fatal, 1)]
    [DataRow(CPLogBaseClass.LogLevel.Warn, 0)]
    [DataRow(CPLogBaseClass.LogLevel.Info, 0)]
    [DataRow(CPLogBaseClass.LogLevel.Debug, 0)]
    [DataRow(CPLogBaseClass.LogLevel.Trace, 0)]
    public void Counter_LogControllerLog_CountsErrorAndFatalOnly(CPLogBaseClass.LogLevel level, int expectedIncrement) {
        using CPClass cp = new(testAppName);
        int before = cp.core.doc.pageCacheErrorCount;
        LogController.log(cp.core, "page cache counter test", level);
        Assert.AreEqual(before + expectedIncrement, cp.core.doc.pageCacheErrorCount);
    }
    //
    [TestMethod]
    public void Counter_LogControllerLog_NullCore_DoesNotThrow() {
        LogController.log(null, "page cache counter test", CPLogBaseClass.LogLevel.Error);
    }
    //
    //====================================================================================================
    // -- cp.Site.ErrorReport (all overloads go through LogController.log)
    //
    [TestMethod]
    public void Counter_SiteErrorReport_Counts() {
        using CPClass cp = new(testAppName);
        int before = cp.core.doc.pageCacheErrorCount;
        cp.Site.ErrorReport("page cache counter test");
        Assert.AreEqual(before + 1, cp.core.doc.pageCacheErrorCount, "ErrorReport(message)");
        cp.Site.ErrorReport(new InvalidOperationException("page cache counter test"));
        Assert.AreEqual(before + 2, cp.core.doc.pageCacheErrorCount, "ErrorReport(ex)");
        cp.Site.ErrorReport(new InvalidOperationException("page cache counter test"), "page cache counter test");
        Assert.AreEqual(before + 3, cp.core.doc.pageCacheErrorCount, "ErrorReport(ex, message)");
    }
    //
    //====================================================================================================
    // -- cp.Log (NLog direct)
    //
    [TestMethod]
    public void Counter_CpLogErrorAndFatal_Count() {
        using CPClass cp = new(testAppName);
        int before = cp.core.doc.pageCacheErrorCount;
        var ex = new InvalidOperationException("page cache counter test");
        cp.Log.Error("page cache counter test");
        cp.Log.Error(ex, "page cache counter test");
        cp.Log.Error(ex);
        cp.Log.Fatal("page cache counter test");
        cp.Log.Fatal(ex, "page cache counter test");
        cp.Log.Fatal(ex);
        Assert.AreEqual(before + 6, cp.core.doc.pageCacheErrorCount);
        cp.Log.Add(CPLogBaseClass.LogLevel.Error, "page cache counter test");
        Assert.AreEqual(before + 7, cp.core.doc.pageCacheErrorCount, "Add(Error) calls Error");
    }
    //
    [TestMethod]
    public void Counter_CpLogBelowError_DoesNotCount() {
        using CPClass cp = new(testAppName);
        int before = cp.core.doc.pageCacheErrorCount;
        cp.Log.Warn("page cache counter test");
        cp.Log.Warn(new InvalidOperationException("page cache counter test"));
        cp.Log.Info("page cache counter test");
        cp.Log.Debug("page cache counter test");
        cp.Log.Trace("page cache counter test");
        cp.Log.Add("page cache counter test");
        Assert.AreEqual(before, cp.core.doc.pageCacheErrorCount);
    }
    //
    //====================================================================================================
    // -- widget exception (swallow site in AddonController.execute)
    //
    [TestMethod]
    public void Counter_WidgetException_PageReturnedAndCounted() {
        string testPageName = $"pagecache{new Random().Next()}";
        HttpContextModel httpContext = TestHttpContext.createForRoute($"/{testPageName}");
        using (CPClass cp = new(testAppName, httpContext)) {
            //
            // arrange
            cp.Site.SetProperty("ALLOW HTML MINIFY", false);
            cp.core.siteProperties.anonymousUserResponseID = 0;
            AddonCollectionModel baseCollection = DbBaseModel.create<AddonCollectionModel>(cp, Contensive.Processor.Constants.baseCollectionGuid);
            AddonModel throwingAddon = DbBaseModel.addDefault<AddonModel>(cp);
            throwingAddon.name = $"TestExceptionAddon {cp.Utils.GetRandomInteger()}";
            throwingAddon.dotNetClass = "Contensive.Processor.Addons.TestExceptionAddon";
            throwingAddon.collectionId = baseCollection.id;
            throwingAddon.save(cp);
            List<AddonListItemModel> addonList = new() {
                new AddonListItemModel() { designBlockTypeGuid = throwingAddon.ccguid, designBlockTypeName = "throwing addon" }
            };
            PageContentModel testPage = DbBaseModel.addDefault<PageContentModel>(cp);
            testPage.name = testPageName;
            testPage.addonList = cp.JSON.Serialize(addonList);
            testPage.save(cp);
            LinkAliasModel linkAlias = DbBaseModel.addDefault<LinkAliasModel>(cp);
            linkAlias.name = testPage.name;
            linkAlias.pageId = testPage.id;
            linkAlias.save(cp);
            cp.core.routeMapRebuild();
            try {
                //
                // act: render in a fresh core, so the runtime addon cache and route map include the addon and page created above
                using CPClass cpRender = new(testAppName, TestHttpContext.createForRoute($"/{testPage.name}"));
                cpRender.core.siteProperties.anonymousUserResponseID = 0;
                int before = cpRender.core.doc.pageCacheErrorCount;
                string doc = cpRender.executeRoute($"/{testPage.name}");
                //
                // assert: the page is still returned (as today) but the error is counted
                Assert.IsTrue(doc.ToLowerInvariant().IndexOf("<body", StringComparison.Ordinal) >= 0, "page returned");
                Assert.IsTrue(cpRender.core.doc.pageCacheErrorCount > before, "widget exception counted");
            } finally {
                DbBaseModel.delete<LinkAliasModel>(cp, linkAlias.id);
                DbBaseModel.delete<PageContentModel>(cp, testPage.id);
                DbBaseModel.delete<AddonModel>(cp, throwingAddon.id);
            }
        }
    }
    //
    [TestMethod]
    public void Counter_CleanPageRender_NotCounted() {
        // -- a page with one working widget must not count errors, or nothing would ever be stored
        string testPageName = $"pagecache{new Random().Next()}";
        HttpContextModel httpContext = TestHttpContext.createForRoute($"/{testPageName}");
        using (CPClass cp = new(testAppName, httpContext)) {
            cp.Site.SetProperty("ALLOW HTML MINIFY", false);
            cp.core.siteProperties.anonymousUserResponseID = 0;
            AddonCollectionModel baseCollection = DbBaseModel.create<AddonCollectionModel>(cp, Contensive.Processor.Constants.baseCollectionGuid);
            AddonModel testAddon = DbBaseModel.addDefault<AddonModel>(cp);
            testAddon.name = $"TestAddon {cp.Utils.GetRandomInteger()}";
            testAddon.dotNetClass = "Contensive.Processor.Addons.TestAddon";
            testAddon.collectionId = baseCollection.id;
            testAddon.save(cp);
            List<AddonListItemModel> addonList = new() {
                new AddonListItemModel() { designBlockTypeGuid = testAddon.ccguid, designBlockTypeName = "test addon" }
            };
            PageContentModel testPage = DbBaseModel.addDefault<PageContentModel>(cp);
            testPage.name = testPageName;
            testPage.addonList = cp.JSON.Serialize(addonList);
            testPage.save(cp);
            LinkAliasModel linkAlias = DbBaseModel.addDefault<LinkAliasModel>(cp);
            linkAlias.name = testPage.name;
            linkAlias.pageId = testPage.id;
            linkAlias.save(cp);
            cp.core.routeMapRebuild();
            try {
                int before = cp.core.doc.pageCacheErrorCount;
                string doc = cp.executeRoute($"/{testPage.name}");
                Assert.IsTrue(doc.ToLowerInvariant().Contains("<body"), "page returned");
                Assert.AreEqual(before, cp.core.doc.pageCacheErrorCount, "no errors counted for a clean render");
            } finally {
                DbBaseModel.delete<LinkAliasModel>(cp, linkAlias.id);
                DbBaseModel.delete<PageContentModel>(cp, testPage.id);
                DbBaseModel.delete<AddonModel>(cp, testAddon.id);
            }
        }
    }
    //
    //
    //====================================================================================================
    // -- redirect-called flag
    //
    private static HttpContextModel webContext() {
        HttpContextModel context = TestHttpContext.createForRoute("/pagecache-redirect-test");
        context.Request.ServerVariables.Add("SERVER_NAME", "localhost");
        context.Request.ServerVariables.Add("REQUEST_METHOD", "GET");
        context.Request.Url = new HttpContentRequestUrl { AbsoluteUri = "http://localhost/pagecache-redirect-test", Port = 80 };
        return context;
    }
    //
    [TestMethod]
    public void Redirect_FiveArgOverload_SetsFlag() {
        using CPClass cp = new(testAppName, webContext());
        cp.core.webServer.redirect("/somewhere-else", "page cache test", false, false, false);
        Assert.IsTrue(cp.core.doc.pageCacheRedirectCalled);
    }
    //
    [TestMethod]
    public void Redirect_TwoArgOverload_SetsFlag() {
        using CPClass cp = new(testAppName, webContext());
        cp.core.webServer.redirect("/somewhere-else", "page cache test");
        Assert.IsTrue(cp.core.doc.pageCacheRedirectCalled);
    }
    //
    [TestMethod]
    public void Redirect_ThreeArgOverload_SetsFlag() {
        using CPClass cp = new(testAppName, webContext());
        cp.core.webServer.redirect("/somewhere-else", "page cache test", false);
        Assert.IsTrue(cp.core.doc.pageCacheRedirectCalled);
    }
    //
    [TestMethod]
    public void Redirect_BlankLinkGuard_SetsFlag() {
        // -- M1: the blank-link guard returns a "Redirecting to" message with no redirect url set; it must still block storing
        using CPClass cp = new(testAppName, webContext());
        // -- core start-up may already have set a redirect (e.g. a domain rule on the test app), so check the guard does not change it
        string redirectBefore = cp.core.webServer.httpContext.Response.redirectUrl;
        string result = cp.core.webServer.redirect("", "page cache test", false, false, false);
        Assert.IsTrue(result.IndexOf("Redirecting to", StringComparison.Ordinal) >= 0);
        Assert.AreEqual(redirectBefore, cp.core.webServer.httpContext.Response.redirectUrl, "blank-link guard set no redirect");
        Assert.IsTrue(cp.core.doc.pageCacheRedirectCalled);
    }
    //
    [TestMethod]
    public void Redirect_CpResponseRedirect_SetsFlag() {
        using CPClass cp = new(testAppName, webContext());
        cp.Response.Redirect("/somewhere-else", "page cache test");
        Assert.IsTrue(cp.core.doc.pageCacheRedirectCalled);
    }
    //
    [TestMethod]
    public void Redirect_NotCalled_FlagFalse() {
        using CPClass cp = new(testAppName, webContext());
        cp.core.webServer.setResponseStatus(WebServerController.httpResponseStatus.OK);
        Assert.IsFalse(cp.core.doc.pageCacheRedirectCalled);
    }
}
