using System;
using Contensive.BaseClasses;
//
namespace Contensive.Processor.Addons {
    //
    //====================================================================================================
    /// <summary>
    /// Page cache tests: adds a head tag with the visit id (the per-visit output an OnNewVisit addon can add before the page cache lookup).
    /// Code created in the namespace.class that can be attached to an addon record for tests.
    /// </summary>
    public class TestPageCacheVisitHeadTagAddon : AddonBaseClass {
        public override object Execute(CPBaseClass cp) {
            cp.Doc.AddHeadTag($"<meta name=\"pagecache-test-visit\" content=\"{cp.Visit.Id}\">");
            return "";
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Page cache tests: reads the request cookie "cart" (a detector).
    /// </summary>
    public class TestPageCacheCookieReadAddon : AddonBaseClass {
        public override object Execute(CPBaseClass cp) {
            return $"<p>cart [{cp.Request.Cookie("cart")}]</p>";
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Page cache tests: calls cp.Doc.BlockPageCache("x").
    /// </summary>
    public class TestPageCacheBlockAddon : AddonBaseClass {
        public override object Execute(CPBaseClass cp) {
            cp.Doc.BlockPageCache("x");
            return "<p>blocked</p>";
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Page cache tests: sets a response cookie that is not a session cookie.
    /// </summary>
    public class TestPageCacheSetCookieAddon : AddonBaseClass {
        public override object Execute(CPBaseClass cp) {
            cp.Response.SetCookie("pagecachetest", "1");
            return "<p>cookie set</p>";
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Page cache tests: prints cp.Request.LinkSource (the raw requested url, a detector).
    /// </summary>
    public class TestPageCacheLinkSourceAddon : AddonBaseClass {
        public override object Execute(CPBaseClass cp) {
            return $"<p>source [{System.Net.WebUtility.HtmlEncode(cp.Request.LinkSource)}]</p>";
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// Page cache tests (F2): prints cp.Request.Page, Path and Link (detectors).
    /// </summary>
    public class TestPageCacheRequestPageAddon : AddonBaseClass {
        public override object Execute(CPBaseClass cp) => $"<p>page [{System.Net.WebUtility.HtmlEncode(cp.Request.Page)}]</p>";
    }
    public class TestPageCacheRequestPathAddon : AddonBaseClass {
        public override object Execute(CPBaseClass cp) => $"<p>path [{System.Net.WebUtility.HtmlEncode(cp.Request.Path)}]</p>";
    }
    public class TestPageCacheRequestLinkAddon : AddonBaseClass {
        public override object Execute(CPBaseClass cp) => $"<p>link [{System.Net.WebUtility.HtmlEncode(cp.Request.Link)}]</p>";
    }
}
