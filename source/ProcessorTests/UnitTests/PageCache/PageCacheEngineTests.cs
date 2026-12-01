using Contensive.Processor.Controllers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Contensive.Processor.Tests.UnitTests.PageCache;
//
//====================================================================================================
/// <summary>
/// Page cache steps 7 and 8 (pure part): epoch, lookup, store, TTL, exceptions, immutable entry (S0 C5), header snapshot (C13),
/// self-contained cookie test (C11), fail-closed global date read (C15) and the epoch-bump rule. No database required.
/// PageCacheEngine.cs is compiled into this project as linked source (Processor is strong-named).
/// </summary>
[TestClass()]
public class PageCacheEngineTests {
    //
    //====================================================================================================
    // -- in-memory stores
    //
    /// <summary>
    /// Like the local memory tier: values are kept by reference, expiry is not checked on read (as CacheController).
    /// </summary>
    private sealed class MemoryStore : IPageCacheStore {
        public readonly ConcurrentDictionary<string, string> values = new ConcurrentDictionary<string, string>();
        public readonly ConcurrentDictionary<string, DateTime> expires = new ConcurrentDictionary<string, DateTime>();
        public int writes;
        public string read(string key) => values.TryGetValue(key, out string value) ? value : "";
        public void write(string key, string value, DateTime invalidationDate) {
            values[key] = value;
            expires[key] = invalidationDate;
            System.Threading.Interlocked.Increment(ref writes);
        }
        /// <summary>simulates CacheController.invalidateAll: every earlier value reads as a miss</summary>
        public void invalidateAll() => values.Clear();
    }
    //
    private sealed class ThrowingStore : IPageCacheStore {
        public bool throwOnRead = true;
        public bool throwOnWrite = true;
        public string read(string key) {
            if (throwOnRead) { throw new InvalidOperationException("read failed"); }
            return "";
        }
        public void write(string key, string value, DateTime invalidationDate) {
            if (throwOnWrite) { throw new InvalidOperationException("write failed"); }
        }
    }
    //
    /// <summary>
    /// S0 C15: the core store throws when the global invalidation date cannot be read. Only the entry key is affected here.
    /// </summary>
    private sealed class GlobalDateFailsStore : IPageCacheStore {
        public readonly MemoryStore inner = new MemoryStore();
        public bool globalDateFails;
        public string read(string key) {
            if (globalDateFails) { throw new InvalidOperationException("page cache, global invalidation date could not be read"); }
            return inner.read(key);
        }
        public void write(string key, string value, DateTime invalidationDate) => inner.write(key, value, invalidationDate);
    }
    //
    private const string key = "pagecache/v1/https/example.com//about/m0";
    private static readonly DateTime now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    //
    private static PageCacheEntry entry(string epoch, DateTime savedUtc, string html = "<html><body><p>page</p></body></html>") {
        return new PageCacheEntry(html, "text/html", new List<PageCacheHeader> { new PageCacheHeader("X-Frame-Options", "SAMEORIGIN") }, 57, "About", epoch, savedUtc);
    }
    //
    //====================================================================================================
    // -- store then hit
    //
    [TestMethod]
    public void StoreThenLookup_Hit_SameBodyAndHeaders() {
        var store = new MemoryStore();
        PageCacheLookupResult first = PageCacheEngine.lookup(store, key, now, now, 300);
        Assert.IsFalse(first.hit);
        Assert.IsFalse(string.IsNullOrEmpty(first.epoch), "epoch created at the first lookup");
        Assert.IsTrue(PageCacheEngine.store(store, key, entry(first.epoch, now), now, 300));
        //
        PageCacheLookupResult second = PageCacheEngine.lookup(store, key, now.AddSeconds(10), now, 300);
        Assert.IsTrue(second.hit, second.reason);
        Assert.AreEqual("<html><body><p>page</p></body></html>", second.entry.html);
        Assert.AreEqual(1, second.entry.headers.Count);
        Assert.AreEqual("X-Frame-Options", second.entry.headers[0].name);
        Assert.AreEqual("SAMEORIGIN", second.entry.headers[0].value);
        Assert.AreEqual(57, second.entry.pageId);
        Assert.AreEqual("About", second.entry.pageTitle);
        Assert.AreEqual("text/html", second.entry.contentType);
    }
    //
    [TestMethod]
    public void Store_UsesTtlAsInvalidationDate_AndBareKey() {
        var store = new MemoryStore();
        string epoch = PageCacheEngine.readOrCreateEpoch(store, now, out _);
        PageCacheEngine.store(store, key, entry(epoch, now), now, 300);
        Assert.AreEqual(now.AddSeconds(300), store.expires[key]);
        Assert.IsTrue(store.values.ContainsKey(key), "the key is passed as given (bare name), the cache adds the app prefix");
        Assert.IsTrue(store.values.ContainsKey(PageCachePolicy.epochCacheKey));
    }
    //
    //====================================================================================================
    // -- epoch
    //
    [TestMethod]
    public void EmptyEpoch_MissAndNewEpochStored() {
        var store = new MemoryStore();
        PageCacheLookupResult result = PageCacheEngine.lookup(store, key, now, now, 300);
        Assert.IsFalse(result.hit);
        Assert.AreEqual("new epoch", result.reason);
        Assert.IsFalse(result.failed, "a new epoch is a normal miss, the render may be stored");
        Assert.AreEqual(result.epoch, store.read(PageCachePolicy.epochCacheKey));
        Assert.IsTrue(Guid.TryParse(result.epoch, out _), "the epoch is a GUID value");
    }
    //
    [TestMethod]
    public void EpochStraddle_RenderStartedBeforeBump_StoredAfter_MissesNext() {
        // -- M4: the entry carries the epoch read at lookup, not the one current at store time
        var store = new MemoryStore();
        PageCacheEngine.readOrCreateEpoch(store, now, out _);
        PageCacheLookupResult lookupBeforeEdit = PageCacheEngine.lookup(store, key, now, now, 300);
        Assert.IsFalse(lookupBeforeEdit.hit);
        //
        // -- an editor saves while the render is running
        Assert.IsTrue(PageCacheEngine.bumpEpoch(store, now));
        //
        // -- the render finishes and is stored with the epoch read at its lookup
        PageCacheEngine.store(store, key, entry(lookupBeforeEdit.epoch, now.AddSeconds(1)), now, 300);
        //
        PageCacheLookupResult next = PageCacheEngine.lookup(store, key, now.AddSeconds(2), now, 300);
        Assert.IsFalse(next.hit);
        Assert.AreEqual("entry epoch is not current", next.reason);
    }
    //
    [TestMethod]
    public void EpochBump_ExistingEntryMisses() {
        var store = new MemoryStore();
        string epoch = PageCacheEngine.readOrCreateEpoch(store, now, out _);
        PageCacheEngine.store(store, key, entry(epoch, now), now, 300);
        Assert.IsTrue(PageCacheEngine.lookup(store, key, now, now, 300).hit);
        PageCacheEngine.bumpEpoch(store, now);
        Assert.AreNotEqual(epoch, store.read(PageCachePolicy.epochCacheKey), "bump stores a new GUID");
        Assert.IsFalse(PageCacheEngine.lookup(store, key, now, now, 300).hit);
    }
    //
    [TestMethod]
    public void InvalidateAll_Miss() {
        var store = new MemoryStore();
        string epoch = PageCacheEngine.readOrCreateEpoch(store, now, out _);
        PageCacheEngine.store(store, key, entry(epoch, now), now, 300);
        store.invalidateAll();
        PageCacheLookupResult result = PageCacheEngine.lookup(store, key, now, now, 300);
        Assert.IsFalse(result.hit);
        Assert.AreNotEqual(epoch, result.epoch);
    }
    //
    //====================================================================================================
    // -- ttl
    //
    [TestMethod]
    public void EntryOlderThanTtl_Miss() {
        // -- the cache does not check TTL on read (file tier never expires), so the entry's savedUtc is checked
        var store = new MemoryStore();
        string epoch = PageCacheEngine.readOrCreateEpoch(store, now, out _);
        PageCacheEngine.store(store, key, entry(epoch, now), now, 300);
        Assert.IsTrue(PageCacheEngine.lookup(store, key, now.AddSeconds(299), now, 300).hit);
        PageCacheLookupResult result = PageCacheEngine.lookup(store, key, now.AddSeconds(300), now, 300);
        Assert.IsFalse(result.hit);
        Assert.AreEqual("entry older than ttl", result.reason);
    }
    //
    [TestMethod]
    public void EmptyBody_NotStored_AndNotServed() {
        var store = new MemoryStore();
        string epoch = PageCacheEngine.readOrCreateEpoch(store, now, out _);
        Assert.IsFalse(PageCacheEngine.store(store, key, entry(epoch, now, ""), now, 300));
        store.write(key, PageCacheEngine.serializeEntry(entry(epoch, now, "")), now.AddSeconds(300));
        Assert.IsFalse(PageCacheEngine.lookup(store, key, now, now, 300).hit);
    }
    //
    [TestMethod]
    public void CorruptEntry_Miss() {
        var store = new MemoryStore();
        PageCacheEngine.readOrCreateEpoch(store, now, out _);
        store.write(key, "{not json", now.AddSeconds(300));
        PageCacheLookupResult result = PageCacheEngine.lookup(store, key, now, now, 300);
        Assert.IsFalse(result.hit);
        Assert.AreEqual("entry could not be read", result.reason);
    }
    //
    //====================================================================================================
    // -- exceptions (M5, C15)
    //
    [TestMethod]
    public void ThrowingStore_LookupMissesAndFails_StoreRefused() {
        var store = new ThrowingStore();
        PageCacheLookupResult result = PageCacheEngine.lookup(store, key, now, now, 300);
        Assert.IsFalse(result.hit);
        Assert.IsTrue(result.failed);
        Assert.AreEqual("", result.epoch, "no epoch, so the render is never stored");
        Assert.IsFalse(PageCacheEngine.store(store, key, entry("e", now), now, 300));
        Assert.IsFalse(PageCacheEngine.bumpEpoch(store, now));
    }
    //
    [TestMethod]
    public void ThrowingEntryRead_Miss() {
        var store = new MemoryStore();
        string epoch = PageCacheEngine.readOrCreateEpoch(store, now, out _);
        PageCacheEngine.store(store, key, entry(epoch, now), now, 300);
        var failing = new EntryReadThrowsStore(store);
        PageCacheLookupResult result = PageCacheEngine.lookup(failing, key, now, now, 300);
        Assert.IsFalse(result.hit);
        Assert.IsTrue(result.failed);
        Assert.IsNull(result.entry);
    }
    //
    private sealed class EntryReadThrowsStore : IPageCacheStore {
        private readonly MemoryStore inner;
        public EntryReadThrowsStore(MemoryStore inner) { this.inner = inner; }
        public string read(string key) {
            if (key != PageCachePolicy.epochCacheKey) { throw new InvalidOperationException("entry read failed"); }
            return inner.read(key);
        }
        public void write(string key, string value, DateTime invalidationDate) => inner.write(key, value, invalidationDate);
    }
    //
    [TestMethod]
    public void GlobalInvalidationDateReadFails_Miss() {
        // -- S0 C15: CacheController counts this exception as a hit; the page cache must count it as a miss
        var store = new GlobalDateFailsStore();
        string epoch = PageCacheEngine.readOrCreateEpoch(store, now, out _);
        PageCacheEngine.store(store, key, entry(epoch, now), now, 300);
        Assert.IsTrue(PageCacheEngine.lookup(store, key, now, now, 300).hit);
        store.globalDateFails = true;
        PageCacheLookupResult result = PageCacheEngine.lookup(store, key, now, now, 300);
        Assert.IsFalse(result.hit);
        Assert.IsTrue(result.failed);
    }
    //
    //====================================================================================================
    // -- immutable entry and concurrent responses (S0 C5)
    //
    [TestMethod]
    public void Entry_IsImmutable() {
        foreach (var property in typeof(PageCacheEntry).GetProperties()) {
            Assert.IsNull(property.GetSetMethod(true), $"PageCacheEntry.{property.Name} has no setter");
        }
        foreach (var property in typeof(PageCacheHeader).GetProperties()) {
            Assert.IsNull(property.GetSetMethod(true), $"PageCacheHeader.{property.Name} has no setter");
        }
        var e = entry("e", now);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<PageCacheHeader>)e.headers).Add(new PageCacheHeader("a", "b")));
    }
    //
    [TestMethod]
    public void Entry_HeaderListIsCopied() {
        var headers = new List<PageCacheHeader> { new PageCacheHeader("a", "1") };
        var e = new PageCacheEntry("<body></body>", "text/html", headers, 1, "t", "e", now);
        headers.Add(new PageCacheHeader("b", "2"));
        Assert.AreEqual(1, e.headers.Count, "later changes to the source list do not reach the entry");
    }
    //
    [TestMethod]
    public void Entry_JsonRoundTrip() {
        var e = entry("epoch-1", now);
        PageCacheEntry copy = PageCacheEngine.deserializeEntry(PageCacheEngine.serializeEntry(e));
        Assert.AreEqual(e.html, copy.html);
        Assert.AreEqual(e.contentType, copy.contentType);
        Assert.AreEqual(e.pageId, copy.pageId);
        Assert.AreEqual(e.pageTitle, copy.pageTitle);
        Assert.AreEqual(e.epoch, copy.epoch);
        Assert.AreEqual(e.savedUtc, copy.savedUtc);
        Assert.AreEqual(1, copy.headers.Count);
        Assert.AreEqual("SAMEORIGIN", copy.headers[0].value);
    }
    //
    [TestMethod]
    public void ConcurrentHits_PerVisitorTokens_StoredEntryStaysClean() {
        // -- two visitors (and many more in parallel) are served from the same stored entry; each response gets its own token,
        // -- and neither the stored value nor any returned entry carries a visitor token
        var store = new MemoryStore();
        string epoch = PageCacheEngine.readOrCreateEpoch(store, now, out _);
        PageCacheEngine.store(store, key, entry(epoch, now), now, 300);
        string storedBefore = store.read(key);
        var responses = new ConcurrentBag<string>();
        var entries = new ConcurrentBag<PageCacheEntry>();
        Parallel.For(0, 64, i => {
            PageCacheLookupResult hit = PageCacheEngine.lookup(store, key, now, now, 300);
            Assert.IsTrue(hit.hit);
            entries.Add(hit.entry);
            responses.Add(PageCacheEngine.injectBeforeBodyEnd(hit.entry.html, PageCacheEngine.getCookieTestScript("f92vo2a8d", $"visit-token-{i}")));
        });
        Assert.AreEqual(64, responses.Distinct().Count(), "each visitor gets its own response");
        for (int i = 0; i < 64; i++) {
            Assert.AreEqual(1, responses.Count(r => r.Contains($"visit-token-{i}'")), $"token {i} appears in exactly one response");
        }
        Assert.AreEqual(storedBefore, store.read(key), "the stored value never changes");
        Assert.IsFalse(store.read(key).Contains("visit-token"), "no per-visitor data in the stored entry");
        foreach (PageCacheEntry e in entries) {
            Assert.AreEqual("<html><body><p>page</p></body></html>", e.html, "no entry instance was modified");
        }
    }
    //
    //====================================================================================================
    // -- response headers snapshot (S0 C13)
    //
    [TestMethod]
    public void HeadersAddedSince_OnlyAfterSnapshot_NoSetCookieOrLocation() {
        var headers = new List<KeyValuePair<string, string>> {
            new KeyValuePair<string, string>("X-Before-Lookup", "1"),
            new KeyValuePair<string, string>("X-Frame-Options", "SAMEORIGIN"),
            new KeyValuePair<string, string>("set-cookie", "a=b"),
            new KeyValuePair<string, string>("Location", "/x"),
            new KeyValuePair<string, string>("LAST-MODIFIED", "Mon, 30 Nov 2026 12:00:00 GMT"),
            new KeyValuePair<string, string>("", "no name")
        };
        List<PageCacheHeader> result = PageCacheEngine.getHeadersAddedSince(headers, 1);
        CollectionAssert.AreEqual(new[] { "X-Frame-Options", "LAST-MODIFIED" }, result.Select(h => h.name).ToArray());
        Assert.AreEqual(0, PageCacheEngine.getHeadersAddedSince(headers, 99).Count);
        Assert.AreEqual(0, PageCacheEngine.getHeadersAddedSince(null, 0).Count);
    }
    //
    //====================================================================================================
    // -- cookie test (step 8, S0 C11)
    //
    [TestMethod]
    public void CookieTestScript_SelfContained() {
        string script = PageCacheEngine.getCookieTestScript("f92vo2a8d", "abc123");
        StringAssert.StartsWith(script, "<script>");
        StringAssert.EndsWith(script, "</script>");
        Assert.IsFalse(script.Contains("ready("), "does not rely on the ready() helper being in the stored page");
        Assert.IsFalse(script.Contains("cj."), "does not rely on core javascript being in the stored page");
        StringAssert.Contains(script, "DOMContentLoaded");
        StringAssert.Contains(script, "XMLHttpRequest");
        StringAssert.Contains(script, "'?f92vo2a8d='+encodeURIComponent('abc123')");
    }
    //
    [TestMethod]
    public void CookieTestScript_EscapesToken() {
        string script = PageCacheEngine.getCookieTestScript("f92vo2a8d", "a'b</script>c\\d");
        Assert.IsFalse(script.Contains("a'b"), "single quote escaped");
        Assert.AreEqual(1, script.Split(new[] { "</script>" }, StringSplitOptions.None).Length - 1, "only the closing tag");
    }
    //
    [TestMethod]
    public void InjectBeforeBodyEnd_Cases() {
        Assert.AreEqual("<body>a<x></body></html>", PageCacheEngine.injectBeforeBodyEnd("<body>a</body></html>", "<x>"));
        Assert.AreEqual("<body>a</body>b<x></BODY>", PageCacheEngine.injectBeforeBodyEnd("<body>a</body>b</BODY>", "<x>"), "before the last body end, any case");
        Assert.AreEqual("no body<x>", PageCacheEngine.injectBeforeBodyEnd("no body", "<x>"), "appended when there is no body end");
        Assert.AreEqual("<body></body>", PageCacheEngine.injectBeforeBodyEnd("<body></body>", ""), "empty fragment changes nothing");
        Assert.AreEqual("<x>", PageCacheEngine.injectBeforeBodyEnd(null, "<x>"));
    }
    //
    [TestMethod]
    [DataRow(false, 1, true)]
    [DataRow(false, 2, false)]
    [DataRow(false, 0, false)]
    [DataRow(true, 1, false)]
    public void AllowCookieTest_FirstPageAndSessionCookiesOnly(bool disableSessionCookies, int pageVisits, bool expected) {
        Assert.AreEqual(expected, PageCacheEngine.allowCookieTest(disableSessionCookies, pageVisits));
    }
    //
    //====================================================================================================
    // -- end-of-request epoch rule (design 6.4, S0 C10)
    //
    [TestMethod]
    [DataRow(false, true, "POST", false, false, true, true, DisplayName = "authenticated editor POST")]
    [DataRow(false, true, "GET", true, false, true, true, DisplayName = "authenticated editor admin route GET")]
    [DataRow(false, true, "GET", false, true, true, true, DisplayName = "authenticated editor remote method GET")]
    [DataRow(false, true, "GET", false, false, true, false, DisplayName = "authenticated editor page GET")]
    [DataRow(false, true, "POST", false, false, false, false, DisplayName = "authenticated non-editor POST (D7)")]
    [DataRow(false, false, "POST", true, true, true, false, DisplayName = "not authenticated")]
    [DataRow(true, false, "GET", false, false, false, true, DisplayName = "bump requested (clipboard paste)")]
    public void ShouldBumpEpoch_TruthTable(bool requested, bool authenticated, string method, bool adminRoute, bool remoteMethod, bool editor, bool expected) {
        Assert.AreEqual(expected, PageCacheEngine.shouldBumpEpoch(requested, authenticated, method, adminRoute, remoteMethod, () => editor));
    }
    //
    [TestMethod]
    public void ShouldBumpEpoch_EditorCheckOnlyWhenNeeded() {
        int calls = 0;
        PageCacheEngine.shouldBumpEpoch(false, false, "POST", true, true, () => { calls++; return true; });
        PageCacheEngine.shouldBumpEpoch(false, true, "GET", false, false, () => { calls++; return true; });
        Assert.AreEqual(0, calls, "the content-manager query does not run for anonymous requests or plain page GETs");
    }
    //
    [TestMethod]
    public void ShouldBumpEpoch_ModeOff_NeverBumps_NoContentManagerQuery() {
        // -- S4 m2: in mode off the rule returns before the content-manager query, even for an authenticated editor POST or a requested bump
        int calls = 0;
        Assert.IsFalse(PageCacheEngine.shouldBumpEpoch(PageCacheMode.off, false, true, "POST", true, true, () => { calls++; return true; }));
        Assert.IsFalse(PageCacheEngine.shouldBumpEpoch(PageCacheMode.off, true, true, "POST", false, false, () => { calls++; return true; }));
        Assert.AreEqual(0, calls, "no content-manager query in mode off");
    }
    //
    [TestMethod]
    [DataRow((int)PageCacheMode.observe)]
    [DataRow((int)PageCacheMode.on)]
    public void ShouldBumpEpoch_ObserveAndOn_FollowTheRule(int modeValue) {
        PageCacheMode mode = (PageCacheMode)modeValue;
        Assert.IsTrue(PageCacheEngine.shouldBumpEpoch(mode, false, true, "POST", false, false, () => true), "authenticated editor POST");
        Assert.IsTrue(PageCacheEngine.shouldBumpEpoch(mode, true, false, "GET", false, false, () => false), "bump requested");
        Assert.IsFalse(PageCacheEngine.shouldBumpEpoch(mode, false, false, "POST", false, false, () => true), "anonymous");
    }
}
