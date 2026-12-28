using Contensive.Processor.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Contensive.Processor.Tests.UnitTests.Security;
//
//====================================================================================================
/// <summary>
/// Job 20261227-contensive5-cache-performance-test, cold start fix 1. Uses the CrawlerPatternLoader class on its own (linked source)
/// and the crawler-user-agents.json that is built with Processor. Needs no app, database or configuration.
/// </summary>
[TestClass()]
public class CrawlerPatternLoaderTests {
    //
    private static readonly string bundledJson = System.IO.File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crawler-user-agents.json"));
    //
    private static List<Regex> loadValid(string json) => CrawlerPatternLoader.load(json, (pattern, ex) => Assert.Fail($"invalid pattern [{pattern}], {ex.Message}"));
    //
    /// <summary>
    /// compiling the patterns is what made the first browser request after an app start slow
    /// </summary>
    [TestMethod]
    public void bundledPatterns_areNotCompiled_andKeepOptions() {
        List<Regex> patterns = loadValid(bundledJson);
        Assert.IsTrue(patterns.Count > 1000, $"only {patterns.Count} patterns");
        foreach (Regex pattern in patterns) {
            Assert.AreEqual(RegexOptions.IgnoreCase, pattern.Options, pattern.ToString());
            Assert.AreEqual(TimeSpan.FromMilliseconds(100), pattern.MatchTimeout, pattern.ToString());
        }
    }
    //
    /// <summary>
    /// the data file lists real user agents for its entries. Each one must still be found.
    /// </summary>
    [TestMethod]
    public void bundledPatterns_findEveryListedCrawler() {
        List<Regex> patterns = loadValid(bundledJson);
        List<string> userAgents = JArray.Parse(bundledJson).SelectMany(entry => entry["instances"] ?? new JArray()).Select(x => (string)x!).ToList();
        Assert.IsTrue(userAgents.Count > 1000, $"only {userAgents.Count} user agents");
        List<string> missed = userAgents.Where(userAgent => !patterns.Any(pattern => pattern.IsMatch(userAgent))).ToList();
        Assert.AreEqual(0, missed.Count, string.Join(Environment.NewLine, missed.Take(10)));
    }
    //
    [TestMethod]
    [DataRow("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36")]
    [DataRow("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0")]
    [DataRow("Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:133.0) Gecko/20100101 Firefox/133.0")]
    [DataRow("Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1")]
    public void bundledPatterns_doNotMatchBrowsers(string userAgent) {
        List<string> matches = loadValid(bundledJson).Where(pattern => pattern.IsMatch(userAgent)).Select(pattern => pattern.ToString()).ToList();
        Assert.AreEqual(0, matches.Count, string.Join(", ", matches));
    }
    //
    [TestMethod]
    public void match_ignoresCase() {
        Assert.IsTrue(loadValid("[{\"pattern\":\"ExampleBot\"}]").Single().IsMatch("mozilla/5.0 (compatible; EXAMPLEBOT/1.0)"));
    }
    //
    [TestMethod]
    public void invalidPattern_isReported_andOthersLoad() {
        var invalid = new List<string>();
        List<Regex> patterns = CrawlerPatternLoader.load("[{\"pattern\":\"one\"},{\"pattern\":\"(\"},{\"pattern\":\"two\"}]", (pattern, ex) => invalid.Add(pattern));
        CollectionAssert.AreEqual(new[] { "one", "two" }, patterns.Select(x => x.ToString()).ToArray());
        CollectionAssert.AreEqual(new[] { "(" }, invalid);
    }
    //
    [TestMethod]
    [DataRow("null")]
    [DataRow("[]")]
    [DataRow("[null,{},{\"pattern\":\"\"},{\"pattern\":null}]")]
    public void noPatterns_returnsEmptyList(string json) {
        Assert.AreEqual(0, loadValid(json).Count);
    }
}
