using Contensive.Processor.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Contensive.Processor.Tests.UnitTests.PageCache;
//
//====================================================================================================
/// <summary>
/// Design step 12: observe mode aggregation (pure, no database), and the aoStatus mode parse.
/// </summary>
[TestClass()]
public class PageCacheObserveAggregatorTests {
    //
    private static readonly DateTime t0 = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    //
    [TestMethod]
    public void Normalize_ReplacesBracketValues() {
        Assert.AreEqual("request cookie [*] not allowed", PageCacheObserveAggregator.normalizeReason("request cookie [_ga] not allowed"));
        Assert.AreEqual("request path [*] is not the canonical path of the page", PageCacheObserveAggregator.normalizeReason("request path [/a/b/c] is not the canonical path of the page"));
        Assert.AreEqual("addons not page cache safe [*]", PageCacheObserveAggregator.normalizeReason("addons not page cache safe [12,34]"));
        Assert.AreEqual("cp.Doc.BlockPageCache [*]", PageCacheObserveAggregator.normalizeReason("cp.Doc.BlockPageCache [a [b] c]"));
        Assert.AreEqual("header-sourced doc property", PageCacheObserveAggregator.normalizeReason("header-sourced doc property x-random-8271"));
        Assert.AreEqual("(none)", PageCacheObserveAggregator.normalizeReason(""));
        Assert.IsTrue(PageCacheObserveAggregator.normalizeReason(new string('a', 1000)).Length <= 120);
    }
    //
    [TestMethod]
    public void TenThousandDistinctUnknownPaths_BoundedLines() {
        //
        // -- every path is unknown, renders the landing page and is refused with a reason that carries the path
        var agg = new PageCacheObserveAggregator(flushEveryRequests: 1000, flushInterval: TimeSpan.FromHours(1), maxGroups: 500, maxSimulatedKeys: 5000);
        var lines = new List<string>();
        for (int i = 0; i < 10000; i++) {
            lines.AddRange(agg.record(t0.AddMilliseconds(i), "app", 1, PageCacheObserveAggregator.decisionWouldNotStore,
                new[] { $"request path [/unknown/path/{i}] is not the canonical path of the page", $"query key [k{i}] not allowed" }, null));
        }
        lines.AddRange(agg.flush(t0.AddMinutes(1)));
        Assert.IsTrue(lines.Count <= 20, $"10 windows x 2 groups at most, was {lines.Count}");
        Assert.AreEqual(10000, SumCounts(lines.Where(x => x.Contains("canonical path"))));
    }
    //
    [TestMethod]
    public void UnboundedDistinctReasons_StayUnderGroupLimit() {
        //
        // -- reasons that stay distinct after normalization (no brackets) can not make more groups than maxGroups, per decision
        var agg = new PageCacheObserveAggregator(100000, TimeSpan.FromHours(1), 50, 100);
        for (int i = 0; i < 5000; i++) {
            agg.record(t0, "app", i, PageCacheObserveAggregator.decisionWouldNotStore, new[] { $"reason number {i} without brackets" }, null);
        }
        List<string> lines = agg.flush(t0);
        Assert.AreEqual(51, lines.Count, "50 groups plus one overflow group");
        Assert.IsTrue(lines.Any(x => x.Contains("page [*]") && x.Contains("limit reached")));
        Assert.AreEqual(5000, SumCounts(lines));
    }
    //
    [TestMethod]
    public void Flush_ByRequestCount_AndByInterval() {
        var agg = new PageCacheObserveAggregator(3, TimeSpan.FromMinutes(5), 100, 100);
        Assert.AreEqual(0, agg.record(t0, "app", 5, PageCacheObserveAggregator.decisionWouldStore, null, null).Count);
        Assert.AreEqual(0, agg.record(t0, "app", 5, PageCacheObserveAggregator.decisionWouldStore, null, null).Count);
        List<string> lines = agg.record(t0, "app", 5, PageCacheObserveAggregator.decisionWouldStore, null, null);
        Assert.AreEqual(1, lines.Count);
        StringAssert.Contains(lines[0], "page [5], decision [would-store], reason [(none)], count [3]");
        //
        Assert.AreEqual(0, agg.record(t0.AddMinutes(1), "app", 5, PageCacheObserveAggregator.decisionWouldStore, null, null).Count);
        lines = agg.record(t0.AddMinutes(6), "app", 6, PageCacheObserveAggregator.decisionNotEligible, new[] { "admin route" }, null);
        Assert.AreEqual(2, lines.Count, "the interval elapsed, both groups flushed");
        Assert.AreEqual(0, agg.flush(t0.AddMinutes(7)).Count, "a flush starts a new window");
    }
    //
    [TestMethod]
    public void Line_HasPageDecisionReasonCountAddonNamesAndSamples() {
        var agg = new PageCacheObserveAggregator();
        agg.record(t0, "myapp", 57, PageCacheObserveAggregator.decisionWouldNotStore, new[] { "addons not page cache safe [12,34]" }, new[] { "Hero Slider", "Event List" });
        agg.record(t0.AddSeconds(5), "myapp", 57, PageCacheObserveAggregator.decisionWouldNotStore, new[] { "addons not page cache safe [12]" }, new[] { "Hero Slider" });
        string line = agg.flush(t0.AddSeconds(10)).Single();
        Console.WriteLine(line);
        StringAssert.Contains(line, "page cache observe, app [myapp], page [57], decision [would-not-store], reason [addons not page cache safe [*]], count [2]");
        StringAssert.Contains(line, "unflagged addons [Event List; Hero Slider]");
        StringAssert.Contains(line, "samples [addons not page cache safe [12,34] | addons not page cache safe [12]]");
        Assert.IsFalse(line.IndexOf('\n') >= 0);
    }
    //
    [TestMethod]
    public void VisitorTextWithNewlines_LineHasNoControlCharacters() {
        // -- S4 m6: a reason with CR/LF from visitor text (a decoded query key) cannot forge a log line
        var agg = new PageCacheObserveAggregator();
        agg.record(t0, "app", 0, PageCacheObserveAggregator.decisionNotEligible, new[] { "query key\r\nFAKE LOG LINE" }, null);
        string line = agg.flush(t0).Single();
        Assert.IsFalse(line.IndexOf('\n') >= 0, line);
        Assert.IsFalse(line.IndexOf('\r') >= 0, line);
        StringAssert.Contains(line, "query keyFAKE LOG LINE");
    }
    //
    [TestMethod]
    public void MultipleReasons_CountedOncePerReason() {
        var agg = new PageCacheObserveAggregator();
        agg.record(t0, "app", 1, PageCacheObserveAggregator.decisionWouldNotStore, new[] { "csrf token issued", "cp.User.Id read" }, null);
        List<string> lines = agg.flush(t0);
        Assert.AreEqual(2, lines.Count);
        Assert.AreEqual(2, SumCounts(lines));
    }
    //
    [TestMethod]
    public void SimulateServe_FirstMissThenHitUntilTtl() {
        var agg = new PageCacheObserveAggregator();
        Assert.IsFalse(agg.simulateServe("app", "k1", t0, 300), "first request would be stored");
        Assert.IsTrue(agg.simulateServe("app", "k1", t0.AddSeconds(100), 300), "would be served");
        Assert.IsFalse(agg.simulateServe("app", "k2", t0.AddSeconds(100), 300), "another key");
        Assert.IsFalse(agg.simulateServe("other", "k1", t0.AddSeconds(100), 300), "another app");
        Assert.IsFalse(agg.simulateServe("app", "k1", t0.AddSeconds(301), 300), "expired, stored again");
        Assert.IsTrue(agg.simulateServe("app", "k1", t0.AddSeconds(302), 300));
    }
    //
    [TestMethod]
    public void SimulateServe_KeySetIsBounded() {
        var agg = new PageCacheObserveAggregator(1000, TimeSpan.FromHours(1), 100, 10);
        for (int i = 0; i < 10000; i++) { Assert.IsFalse(agg.simulateServe("app", $"/unknown/{i}", t0, 300)); }
        Assert.IsTrue(agg.simulateServe("app", "/unknown/0", t0, 300), "a tracked key is still served");
        Assert.IsFalse(agg.simulateServe("app", "/unknown/9999", t0, 300), "a key beyond the limit is never tracked");
        Assert.IsTrue(agg.simulateServe("app", "/unknown/5000-new", t0.AddSeconds(400), 300) == false);
    }
    //
    [TestMethod]
    public void AoStatus_ModeParse_OnlyOnIsActive() {
        Assert.IsTrue(Contensive.Addons.Status.PerformanceDiagnosticsController.IsPageCacheModeOn("on"));
        Assert.IsTrue(Contensive.Addons.Status.PerformanceDiagnosticsController.IsPageCacheModeOn(" ON "));
        Assert.IsFalse(Contensive.Addons.Status.PerformanceDiagnosticsController.IsPageCacheModeOn("observe"));
        Assert.IsFalse(Contensive.Addons.Status.PerformanceDiagnosticsController.IsPageCacheModeOn("off"));
        Assert.IsFalse(Contensive.Addons.Status.PerformanceDiagnosticsController.IsPageCacheModeOn(""));
        Assert.IsFalse(Contensive.Addons.Status.PerformanceDiagnosticsController.IsPageCacheModeOn(null));
        Assert.IsFalse(Contensive.Addons.Status.PerformanceDiagnosticsController.IsPageCacheModeOn("true"));
        //
        // -- same answer as the core parse
        foreach (string value in new[] { "on", "ON", "observe", "off", "", "x", " on " }) {
            Assert.AreEqual(PageCachePolicy.parseMode(value) == PageCacheMode.on, Contensive.Addons.Status.PerformanceDiagnosticsController.IsPageCacheModeOn(value), value);
        }
    }
    //
    [TestMethod]
    public void Profiler_NullCore_NoPageCacheFields() {
        var p = new RenderProfilerController();
        Assert.IsFalse(p.getLogJson(null).Contains("pageCache"));
        Assert.IsFalse(p.getHtmlComment(null).Contains("pageCache"));
    }
    //
    private static long SumCounts(IEnumerable<string> lines) {
        long total = 0;
        foreach (string line in lines) {
            int start = line.IndexOf("count [", StringComparison.Ordinal) + 7;
            int end = line.IndexOf(']', start);
            total += long.Parse(line.Substring(start, end - start));
        }
        return total;
    }
}
