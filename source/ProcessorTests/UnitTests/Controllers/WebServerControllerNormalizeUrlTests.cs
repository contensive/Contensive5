
using Contensive.Processor;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Contensive.Processor.Tests.TestConstants;

namespace Contensive.Processor.Tests.UnitTests.Controllers;
//
//====================================================================================================
/// <summary>
/// Tests for WebServerController.normalizeUrl() — specifically the fix that passes through
/// absolute URIs with non-http(s) schemes (e.g. claude://) instead of treating them as
/// relative paths on the site.
/// </summary>
//====================================================================================================
//
[TestClass()]
public class WebServerControllerNormalizeUrlTests {
    //
    // -- Custom scheme: claude:// (the bug that was reported)
    //
    [TestMethod]
    public void NormalizeUrl_ClaudeScheme_PassedThrough() {
        using (var cp = new CPClass(testAppName)) {
            string input = "claude://claude.ai/mcp-auth-callback/sdk?code=abc123&state=xyz";
            string result = cp.core.webServer.normalizeUrl(input, out string absoluteUrl, out string rootRelativeUrl);
            Assert.AreEqual(input, result, "Custom-scheme URI should pass through unchanged");
            Assert.AreEqual(input, absoluteUrl, "absoluteUrl should equal the original URI for custom schemes");
            Assert.AreEqual("", rootRelativeUrl, "rootRelativeUrl should be empty for custom schemes");
        }
    }
    //
    // -- Custom scheme without query string
    //
    [TestMethod]
    public void NormalizeUrl_ClaudeSchemeNoQuery_PassedThrough() {
        using (var cp = new CPClass(testAppName)) {
            string input = "claude://claude.ai/mcp-auth-callback/sdk";
            string result = cp.core.webServer.normalizeUrl(input, out string absoluteUrl, out string rootRelativeUrl);
            Assert.AreEqual(input, result);
            Assert.AreEqual(input, absoluteUrl);
            Assert.AreEqual("", rootRelativeUrl);
        }
    }
    //
    // -- Another custom scheme (vscode://)
    //
    [TestMethod]
    public void NormalizeUrl_VscodeScheme_PassedThrough() {
        using (var cp = new CPClass(testAppName)) {
            string input = "vscode://extension.auth/callback?code=test&state=s";
            string result = cp.core.webServer.normalizeUrl(input, out string absoluteUrl, out string rootRelativeUrl);
            Assert.AreEqual(input, result);
            Assert.AreEqual(input, absoluteUrl);
        }
    }
    //
    // -- http://localhost (terminal login) must still work — this starts with "http" so it
    // -- goes through the existing path and should NOT be intercepted by the new check
    //
    [TestMethod]
    public void NormalizeUrl_HttpLocalhost_NotIntercepted() {
        using (var cp = new CPClass(testAppName)) {
            string input = "http://localhost:3000/callback?code=abc&state=xyz";
            string result = cp.core.webServer.normalizeUrl(input, out string absoluteUrl, out string rootRelativeUrl);
            // http:// URLs start with "http", so they go through the existing path unchanged
            Assert.AreEqual(input, result, "http://localhost should pass through the existing http path");
            Assert.AreEqual(input, absoluteUrl);
        }
    }
    //
    // -- https:// redirect must still work
    //
    [TestMethod]
    public void NormalizeUrl_HttpsUrl_NotIntercepted() {
        using (var cp = new CPClass(testAppName)) {
            string input = "https://example.com/oauth/callback?code=abc&state=xyz";
            string result = cp.core.webServer.normalizeUrl(input, out string absoluteUrl, out string rootRelativeUrl);
            Assert.AreEqual(input, result, "https:// URLs should pass through the existing http path");
            Assert.AreEqual(input, absoluteUrl);
        }
    }
    //
    // -- Relative path must still be treated as relative (the original behaviour)
    //
    [TestMethod]
    public void NormalizeUrl_RelativePath_StillTreatedAsRelative() {
        using (var cp = new CPClass(testAppName)) {
            string input = "some/relative/path";
            string result = cp.core.webServer.normalizeUrl(input, out string absoluteUrl, out string rootRelativeUrl);
            // A relative path should NOT equal the input — the method prepends the request path
            Assert.AreNotEqual(input, absoluteUrl, "Relative paths should be made absolute");
            Assert.IsFalse(string.IsNullOrEmpty(rootRelativeUrl), "rootRelativeUrl should be populated for relative paths");
        }
    }
    //
    // -- Root-relative path must still work
    //
    [TestMethod]
    public void NormalizeUrl_RootRelativePath_StillWorks() {
        using (var cp = new CPClass(testAppName)) {
            string input = "/admin/logout";
            string result = cp.core.webServer.normalizeUrl(input, out string absoluteUrl, out string rootRelativeUrl);
            // Root-relative paths go through the existing non-http branch
            Assert.IsFalse(string.IsNullOrEmpty(absoluteUrl), "absoluteUrl should be populated for root-relative paths");
        }
    }
    //
    // -- Query-string-only input must still work
    //
    [TestMethod]
    public void NormalizeUrl_QueryStringOnly_StillWorks() {
        using (var cp = new CPClass(testAppName)) {
            string input = "?page=2&sort=name";
            string result = cp.core.webServer.normalizeUrl(input, out string absoluteUrl, out string rootRelativeUrl);
            Assert.IsFalse(string.IsNullOrEmpty(absoluteUrl), "absoluteUrl should be populated for query-string inputs");
        }
    }
    //
    // -- Malformed URI with :// but not a valid scheme should still be treated as relative
    //
    [TestMethod]
    public void NormalizeUrl_MalformedUriWithSchemeMarker_TreatedAsRelative() {
        using (var cp = new CPClass(testAppName)) {
            string input = "not-a-valid-uri://";
            // Uri.TryCreate may or may not parse this as absolute depending on the runtime.
            // If it's parsed as absolute with a non-http scheme, it passes through.
            // If it's not parseable, it falls into the relative-path branch.
            // Either way, it shouldn't throw.
            string result = cp.core.webServer.normalizeUrl(input, out string absoluteUrl, out string rootRelativeUrl);
            Assert.IsNotNull(result, "Should not throw on malformed URI");
        }
    }
    //
    // -- Custom scheme with query string already present (the separator logic test)
    //
    [TestMethod]
    public void NormalizeUrl_CustomSchemeWithExistingQuery_PassedThrough() {
        using (var cp = new CPClass(testAppName)) {
            string input = "myapp://callback?existing=param&code=abc123";
            string result = cp.core.webServer.normalizeUrl(input, out string absoluteUrl, out string rootRelativeUrl);
            Assert.AreEqual(input, result, "Custom-scheme URI with existing query should pass through unchanged");
            Assert.AreEqual(input, absoluteUrl);
            Assert.AreEqual("", rootRelativeUrl);
        }
    }
    //
    // -- ftp:// scheme (another non-http absolute URI)
    //
    [TestMethod]
    public void NormalizeUrl_FtpScheme_PassedThrough() {
        using (var cp = new CPClass(testAppName)) {
            string input = "ftp://files.example.com/document.pdf";
            string result = cp.core.webServer.normalizeUrl(input, out string absoluteUrl, out string rootRelativeUrl);
            Assert.AreEqual(input, result, "ftp:// URI should pass through unchanged");
            Assert.AreEqual(input, absoluteUrl);
            Assert.AreEqual("", rootRelativeUrl);
        }
    }
    //
    // -- Null input must not throw (code review finding F3)
    //
    [TestMethod]
    public void NormalizeUrl_NullInput_ReturnsEmpty() {
        using (var cp = new CPClass(testAppName)) {
            string result = cp.core.webServer.normalizeUrl(null, out string absoluteUrl, out string rootRelativeUrl);
            Assert.AreEqual("", result, "Null input should return empty string");
            Assert.AreEqual("", absoluteUrl);
            Assert.AreEqual("", rootRelativeUrl);
        }
    }
    //
    // -- Empty string input must not throw
    //
    [TestMethod]
    public void NormalizeUrl_EmptyInput_ReturnsEmpty() {
        using (var cp = new CPClass(testAppName)) {
            string result = cp.core.webServer.normalizeUrl("", out string absoluteUrl, out string rootRelativeUrl);
            Assert.AreEqual("", result, "Empty input should return empty string");
            Assert.AreEqual("", absoluteUrl);
            Assert.AreEqual("", rootRelativeUrl);
        }
    }
    //
    // -- Uppercase custom scheme (case-insensitive scheme check)
    //
    [TestMethod]
    public void NormalizeUrl_UppercaseCustomScheme_PassedThrough() {
        using (var cp = new CPClass(testAppName)) {
            string input = "CLAUDE://claude.ai/mcp-auth-callback/sdk";
            string result = cp.core.webServer.normalizeUrl(input, out string absoluteUrl, out string rootRelativeUrl);
            Assert.AreEqual(input, result, "Uppercase custom scheme should pass through unchanged");
            Assert.AreEqual(input, absoluteUrl);
            Assert.AreEqual("", rootRelativeUrl);
        }
    }
}
