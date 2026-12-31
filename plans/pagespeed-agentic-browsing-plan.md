# PageSpeed Performance & Agentic Browsing Fix Plan

This plan addresses issues found by running Google PageSpeed Insights and the Lighthouse Agentic Browsing audit on www.contensive.com. Fixes are organized into three categories:

1. **Fix this site** -- contensive.com-specific configuration and content changes
2. **Diagnostic checks** -- additions to the /status endpoint so every Contensive site is monitored
3. **Platform fixes** -- changes to the base Contensive5 platform that fix problems during upgrade

---

## Current State Summary

### PageSpeed Findings (Mobile)

| Issue | Severity | Root Cause |
|-------|----------|------------|
| No `<meta name="viewport">` on public pages | Critical | `getHtmlHead()` doesn't add it; only the admin site does |
| Images lack `width`/`height` attributes | High | `HtmlController.img()` overloads allow omitting dimensions |
| Images lack `loading="lazy"` | High | No lazy-loading support in `HtmlController.img()` |
| No responsive images (`srcset`/`sizes`) | High | Plan exists (plans/plan-img-srcset.md); `GetImgSrcSet()` already implemented in CPBase/Processor but not yet used by widgets |
| No preconnect/dns-prefetch hints | Medium | No platform support for resource hints |
| Synchronous third-party scripts (Facebook SDK, Clarity) | Medium | Site configuration, not platform |
| CSS merge/purge may not be enabled | Medium | Gated by site properties `Allow CSS Merge` / `Allow CSS Purge` |
| No `font-display: swap` on custom fonts | Medium | No platform support for font-display |
| No structured data (JSON-LD) on the home page | Medium | Platform supports it via `addStructuredData()`; site doesn't use it |

### Agentic Browsing Findings (Lighthouse 13.3+)

| Audit | Status | Detail |
|-------|--------|--------|
| `llms.txt` | Missing | No `/llms.txt` file exists (404) |
| `ai-catalog.json` (ARD Schema) | Missing | No `/ai-catalog.json` file; added in Lighthouse 13.5 |
| WebMCP Schema Validity | N/A | No WebMCP annotations -- won't penalize |
| WebMCP Tool Registration | N/A | No tools registered |
| WebMCP Form Coverage | N/A | Forms not annotated |
| Accessibility Tree | Likely failing | Missing semantic structure for agent parsing |
| CLS (Layout Shift) | Likely failing | Images without width/height; no viewport meta |

### Existing Platform Infrastructure

- **`/status` endpoint** (`addons/aoStatus/server/Status/StatusRemoteMethod.cs`) already has a comprehensive diagnostic framework with security, performance, SEO, crawl health, and reliability sections
- **Diagnostic addons** are auto-discovered via `(diagnostic>0)` on the addon record; any addon flagged as diagnostic runs during `/status` and must return "ok" to pass
- **`StatusResponseModel`** (`source/CPBase/BaseModels/StatusResponseModel.cs`) already has `seo`, `crawlHealth`, `performance`, and `security` sections in its JSON response
- **Remote method addons** auto-register as routes when `remoteMethod=true` -- the same pattern as `robots.txt`
- **IIS web.config** already allows `.txt`, `.xml`, `.json` file extensions
- **`HtmlController.getHtmlHead()`** at `source/Processor/Controllers/HtmlController.cs:2908` is the central place where the HTML head is assembled
- **`HtmlController.getHtmlDoc()`** at line 2862 already outputs `<html lang="en-US">`
- **`GetImgSrcSet()`** is already implemented in `CPImageBaseClass` and `ImageController` but not yet wired into any widget layouts
- **`sitemap.xml`** is already provided by the external `aoSEOSiteMap` addon collection (Tier 3, data/UI-only) and installed on production sites

---

## Category 1: Fix This Site (contensive.com)

These are configuration and content changes specific to www.contensive.com that don't require platform code changes.

### 1.1 Create `/llms.txt` content

Create an `llms.txt` file for the site. This is a markdown-like file that tells AI agents what the site is about. Requirements per the Lighthouse audit:

- Must have an H1 heading
- Must not be too short
- Must contain links to key pages

Content should describe Contensive as a platform, link to key product pages, the blog, the contact page, and any API/developer documentation. This will be served by the new platform llms.txt addon (see 3.6).

### 1.2 Add structured data (JSON-LD) to the home page

Use the platform's existing `cp.Doc.AddStructuredData()` method (or the page/template structured data field) to add:

- `Organization` schema with name, logo, URL, social profiles
- `WebSite` schema with search action
- `WebPage` schema on the home page

The platform already supports this at `HtmlController.cs:3333`. This just needs content authored in the page or template structured data fields.

### 1.3 Defer third-party scripts

For the site's Google Analytics, Microsoft Clarity, and Facebook SDK scripts, ensure they are loaded with `defer` or `async` attributes. The Facebook SDK (`//connect.facebook.net/en_US/all.js`) currently loads synchronously.

These are typically added via the site's template or page head tags. Update them to use `async` or `defer`.

### 1.4 Enable CSS merge and CSS purge

Verify these site properties are set on the production site:
- `Allow CSS Merge` = `true`
- `Allow CSS Purge` = `true`

These are already supported in the platform (`CssMergeController.cs`) but default to `false`.

### 1.5 Verify Open Graph meta tags are rendering

The addon exists at `source/Processor/Addons/PageManager/OpenGraphEndOfBodyClass.cs` and adds `og:title`, `og:type`, `og:url`, `og:image`, `og:description`, `twitter:card`, `twitter:title`, `twitter:description`, `twitter:image`. Verify this addon is active and that pages have the data populated (title, description, image).

### 1.6 Add preconnect hints via site template head tags

Add these to the site template's head tags or as an addon `otherHeadTags`:

```html
<link rel="preconnect" href="https://www.googletagmanager.com" crossorigin>
<link rel="preconnect" href="https://www.clarity.ms" crossorigin>
<link rel="dns-prefetch" href="https://connect.facebook.net">
```

### 1.7 Create `ai-catalog.json` content

Create a minimal ARD (Agent-Readable Description) catalog for the site. This is the newest Lighthouse audit (13.5). Content should describe the site's available pages and any API endpoints. This will be served by the new platform ai-catalog.json addon (see 3.7).

---

## Category 2: Diagnostic Checks (/status endpoint)

These additions to the `/status` diagnostic system ensure every Contensive site is monitored for the issues found above. The `/status` endpoint already supports both hard failures (error status) and warnings. Performance/SEO/agentic checks should be **warnings** initially, not hard failures, to avoid breaking existing monitoring for sites that haven't yet been updated.

### 2.1 Add PageSpeed readiness diagnostics to StatusResponseModel

Add a new `StatusPageSpeedModel` to `StatusResponseModel` in `source/CPBase/BaseModels/StatusResponseModel.cs`:

```csharp
public StatusPageSpeedModel pageSpeed { get; set; }

public class StatusPageSpeedModel {
    /// <summary>True if the site has the viewport meta tag configured</summary>
    public bool viewportMetaTagPresent { get; set; }
    /// <summary>True if CSS merge is enabled</summary>
    public bool cssMergeEnabled { get; set; }
    /// <summary>True if CSS purge is enabled</summary>
    public bool cssPurgeEnabled { get; set; }
    /// <summary>True if the page cache is active</summary>
    public bool pageCacheActive { get; set; }
    /// <summary>True if at least one structured data block is configured on the landing page</summary>
    public bool structuredDataPresent { get; set; }
    /// <summary>True if a custom favicon is configured (not the default)</summary>
    public bool customFaviconPresent { get; set; }
}
```

### 2.2 Add Agentic Browsing diagnostics to StatusResponseModel

Add a new `StatusAgenticModel` to `StatusResponseModel`:

```csharp
public StatusAgenticModel agentic { get; set; }

public class StatusAgenticModel {
    /// <summary>True if the site has an llms.txt configured</summary>
    public bool llmsTxtPresent { get; set; }
    /// <summary>True if the site has an ai-catalog.json configured</summary>
    public bool aiCatalogPresent { get; set; }
    /// <summary>True if the HTML lang attribute is set</summary>
    public bool htmlLangPresent { get; set; }
    /// <summary>True if robots.txt is reachable and not empty</summary>
    public bool robotsTxtValid { get; set; }
    /// <summary>True if the sitemap is reachable</summary>
    public bool sitemapPresent { get; set; }
}
```

### 2.3 Create PageSpeedDiagnosticsController

Create `addons/aoStatus/server/Status/PageSpeedDiagnosticsController.cs` following the same pattern as `PerformanceDiagnosticsController.cs`:

```csharp
public static class PageSpeedDiagnosticsController {
    public static StatusResponseModel.StatusPageSpeedModel GetPageSpeedInfo(CPBaseClass cp) {
        return new StatusResponseModel.StatusPageSpeedModel {
            viewportMetaTagPresent = true, // always true after platform fix 3.1
            cssMergeEnabled = cp.Site.GetBoolean("Allow CSS Merge", false),
            cssPurgeEnabled = cp.Site.GetBoolean("Allow CSS Purge", false),
            pageCacheActive = PerformanceDiagnosticsController.GetPageCacheActive(cp),
            structuredDataPresent = CheckStructuredData(cp),
            customFaviconPresent = !string.IsNullOrEmpty(cp.Site.GetText("FaviconFilename", ""))
        };
    }
}
```

### 2.4 Create AgenticDiagnosticsController

Create `addons/aoStatus/server/Status/AgenticDiagnosticsController.cs`:

```csharp
public static class AgenticDiagnosticsController {
    public static StatusResponseModel.StatusAgenticModel GetAgenticInfo(CPBaseClass cp) {
        return new StatusResponseModel.StatusAgenticModel {
            llmsTxtPresent = !string.IsNullOrEmpty(cp.Site.GetText("llmsTxtContent", "")),
            aiCatalogPresent = !string.IsNullOrEmpty(cp.Site.GetText("aiCatalogContent", "")),
            htmlLangPresent = true, // always true (platform outputs lang="en-US")
            robotsTxtValid = !string.IsNullOrEmpty(cp.Site.GetText("robotsTxt", "")),
            sitemapPresent = CheckSitemapAddonInstalled(cp) // aoSEOSiteMap collection
        };
    }
}
```

### 2.5 Add warning checks to StatusRemoteMethod.RunSiteDiagnostics

Add these as **warning-only** checks (same pattern as the existing robots.txt and Script Code warnings). These don't fail the status check but appear in the warnings list:

**In `StatusRemoteMethod.cs` RunSiteDiagnostics, after the existing warning checks:**

1. **CSS merge not enabled**: warning if `Allow CSS Merge` is false
2. **No structured data on landing page**: warning if the domain's root page has no structured data
3. **No llms.txt content**: warning if the site property `llmsTxtContent` is empty
4. **aoSEOSiteMap not installed**: warning if the sitemap addon collection is not installed

### 2.6 Wire new diagnostics into StatusRemoteMethod.BuildResponse

In `StatusRemoteMethod.cs`, call the new controllers in the `showDetail` block (same pattern as security, performance, reliability):

```csharp
// existing pattern:
security = SecurityDiagnosticsController.GetSecurityInfo(cp);
performance = PerformanceDiagnosticsController.GetPerformanceInfo(cp);
reliability = ...;
// add:
pageSpeed = PageSpeedDiagnosticsController.GetPageSpeedInfo(cp);
agentic = AgenticDiagnosticsController.GetAgenticInfo(cp);
```

---

## Category 3: Platform Fixes (Contensive5 base)

These are changes to the Contensive5 platform code that fix problems for all sites during upgrade.

### 3.1 Add viewport meta tag to public pages

**File:** `source/Processor/Controllers/HtmlController.cs`, method `getHtmlHead()` (line 2908)

Add `<meta name="viewport" content="width=device-width, initial-scale=1">` to the head output. This should be added early in the method, before the CSS/JS section. The admin site already adds this at `AdminAddon.cs:33`; the public rendering path does not.

**Location:** After the generator meta tag (line 2974) and before the noFollow block (line 2977):

```csharp
headList.Add("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
```

**Impact:** Every Contensive site immediately gets a proper viewport tag on upgrade. This is the single highest-impact fix for mobile PageSpeed scores.

### 3.2 Add charset meta tag to public pages

**File:** `source/Processor/Controllers/HtmlController.cs`, method `getHtmlHead()`

Add `<meta charset="utf-8">` as the first item in the head. The admin site adds this (`AdminAddon.cs:30`) but public pages do not.

```csharp
headList.Add("<meta charset=\"utf-8\">");
```

### 3.3 Add `loading="lazy"` support to HtmlController.img()

**File:** `source/Processor/Controllers/HtmlController.cs`, the `img()` static methods (line 3747+)

Add a `loading` parameter to the `img()` helper and add an overload:

```csharp
public static string img(string src, string alt, int widthPx, int heightPx, string htmlClass, string loading) {
    // renders: <img src="" alt="" width="" height="" class="" loading="">
}
```

This doesn't change the existing overloads (no breaking change). Addons that call `img()` can opt in to `loading="lazy"` by using the new overload.

### 3.4 Add site property for preconnect hints

**File:** `source/Processor/Controllers/HtmlController.cs`, method `getHtmlHead()`

Add a site property `Preconnect Origins` (comma-separated list of origins). If set, render `<link rel="preconnect" href="..." crossorigin>` for each origin. Add these before CSS/JS in the head.

This lets site administrators add preconnect hints without modifying templates.

### 3.5 Improve robots.txt defaults

**File:** `source/Processor/Addons/RobotsTxt/RobotsTxt.cs`

When the site property `robotsTxt` is empty (new install), generate a default robots.txt that includes:

```
User-agent: *
Disallow: /admin/
Disallow: /*?*method=

Sitemap: https://{domain}/sitemap.xml
```

The `/status` diagnostic already checks for the `method=` block (line 285-313 of StatusRemoteMethod.cs). This makes new installs correct by default.

### 3.6 Add llms.txt remote method addon

**New file:** `source/Processor/Addons/LlmsTxt/LlmsTxtClass.cs`

Following the exact same pattern as `RobotsTxtClass`:

```csharp
public class LlmsTxtClass : AddonBaseClass {
    public override object Execute(CPBaseClass cp) {
        string result = "";
        try {
            CoreController core = ((CPClass)cp).core;
            result = core.siteProperties.getText("llmsTxtContent");
            if (string.IsNullOrEmpty(result)) {
                // return 404 if no content configured
                core.webServer.responseStatus = "404 Not Found";
                core.webServer.responseContentType = "text/plain";
                core.doc.continueProcessing = false;
                return "Not Found";
            }
            core.webServer.responseContentType = "text/plain; charset=utf-8";
            core.doc.continueProcessing = false;
        } catch (Exception ex) {
            cp.Site.ErrorReport(ex);
        }
        return result;
    }
}
```

**Collection XML:** Add this addon to `aoBase51.xml` with:
- `RemoteMethod` = Yes
- Addon name = `llms.txt` (this becomes the route)

**IIS:** `.txt` extension is already allowed in web.config (line 92). Add a handler entry for `llms.txt` following the same `TransferRequestHandler` pattern as `robots.txt` (web.config line 60).

**Site property:** `llmsTxtContent` -- site administrators author their llms.txt content here. When empty, the endpoint returns 404 (so it won't be flagged as "malformed" by Lighthouse, which only penalizes malformed files, not missing ones).

### 3.7 Add ai-catalog.json remote method addon

**New file:** `source/Processor/Addons/AiCatalog/AiCatalogClass.cs`

Same pattern as llms.txt above, but serves `application/json` content type and reads from site property `aiCatalogContent`. Returns 404 when empty.

**Collection XML:** Add to `aoBase51.xml` with `RemoteMethod=Yes`, name = `ai-catalog.json`.

**IIS:** `.json` extension is already allowed in web.config (line 90).

### 3.8 Add `font-display: swap` to CSS merge output

**File:** `source/Processor/Controllers/CssMergeController.cs`

When merging CSS, scan for `@font-face` blocks that don't include `font-display` and inject `font-display: swap;`. This prevents Flash of Invisible Text (FOIT) for all custom fonts loaded through the CSS merge pipeline.

This is a moderate-complexity text processing change. If too risky, an alternative is to document the requirement and let site builders add it themselves.

### 3.9 Default `Allow CSS Merge` to true for new installs

**File:** `source/Processor/Controllers/SitePropertyController.cs`, line 1010

Change the default for `allowCssMerge` from `false` to `true`. Existing sites that have explicitly set it to false will be unaffected (the property is already in their database). New installs get the performance benefit by default.

Consider the same for `allowCssPurge` -- but CSS purge is more aggressive and may break sites with dynamic class names, so it's better left as opt-in.

---

## Implementation Order

### Phase 1: Highest Impact Platform Fixes

These changes have the biggest impact on PageSpeed scores across all sites:

1. **3.1** Add viewport meta tag (single line change, massive mobile impact)
2. **3.2** Add charset meta tag (single line change)
3. **3.5** Improve robots.txt defaults
4. **3.9** Default CSS merge to true

### Phase 2: New Endpoints

These add the agentic browsing infrastructure:

5. **3.6** Add llms.txt addon and IIS handler
6. **3.7** Add ai-catalog.json addon

Note: sitemap.xml is already provided by the external `aoSEOSiteMap` addon collection and is installed on production sites.

### Phase 3: Diagnostic Monitoring

These add visibility into site health:

7. **2.1** Add StatusPageSpeedModel to StatusResponseModel
8. **2.2** Add StatusAgenticModel to StatusResponseModel
9. **2.3** Create PageSpeedDiagnosticsController
10. **2.4** Create AgenticDiagnosticsController
11. **2.5** Add warning checks to RunSiteDiagnostics
12. **2.6** Wire into BuildResponse

### Phase 4: Image & Asset Optimization

These require more testing and coordination with addon collections:

13. **3.3** Add `loading="lazy"` to HtmlController.img()
14. **3.4** Add preconnect hints site property
15. **3.8** Add font-display:swap to CSS merge
16. Wire `GetImgSrcSet()` into widget layouts (per existing plan-img-srcset.md)

### Phase 5: Site-Specific Content (contensive.com)

These can happen in parallel with any phase:

17. **1.1** Author llms.txt content
18. **1.2** Add structured data to home page
19. **1.3** Defer third-party scripts in templates
20. **1.4** Enable CSS merge/purge site properties
21. **1.5** Verify Open Graph rendering
22. **1.6** Add preconnect hints to templates
23. **1.7** Author ai-catalog.json content

---

## Files Modified (Summary)

### Platform (Contensive5 repo)

| File | Changes |
|------|---------|
| `source/Processor/Controllers/HtmlController.cs` | Add viewport meta, charset meta, img() loading param |
| `source/Processor/Controllers/SitePropertyController.cs` | Add llmsTxtContent, aiCatalogContent properties; change CSS merge default |
| `source/Processor/Controllers/CssMergeController.cs` | Add font-display:swap injection |
| `source/Processor/Addons/RobotsTxt/RobotsTxt.cs` | Generate default robots.txt when empty |
| `source/Processor/Addons/LlmsTxt/LlmsTxtClass.cs` | New file: llms.txt remote method |
| `source/Processor/Addons/AiCatalog/AiCatalogClass.cs` | New file: ai-catalog.json remote method |
| `source/Processor/aoBase51.xml` | Add llms.txt, ai-catalog.json addon records |
| `source/iisDefaultSite/Web.config` | Add handler for llms.txt |
| `source/CPBase/BaseModels/StatusResponseModel.cs` | Add StatusPageSpeedModel, StatusAgenticModel |

### Status Addon (aoStatus)

| File | Changes |
|------|---------|
| `addons/aoStatus/server/Status/StatusRemoteMethod.cs` | Wire new diagnostics, add warnings |
| `addons/aoStatus/server/Status/PageSpeedDiagnosticsController.cs` | New file |
| `addons/aoStatus/server/Status/AgenticDiagnosticsController.cs` | New file |

---

## References

- [Google Lighthouse Agentic Browsing (DebugBear)](https://www.debugbear.com/blog/lighthouse-agentic-browsing)
- [Lighthouse Agentic Browsing: What It Actually Checks](https://contextbolt.com/blog/lighthouse-agentic-browsing/)
- [Agentic Search Optimization Guide](https://aisearch.similarweb.com/blog/agentic-search-optimization/)
- [Google adds Agentic Browsing to Lighthouse (Semrush)](https://www.semrush.com/blog/google-adds-agentic-browsing-category-to-lighthouse/)
- Existing srcset plan: `plans/plan-img-srcset.md`
- Existing diagnostic framework: `addons/aoStatus/server/Status/StatusRemoteMethod.cs`
