using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
//
namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// Observe mode reporting (design step 12, M2). Pure, no core access (also compiled into ProcessorTests as linked source).
    /// Every observed request is counted into a group of (scope, page id, decision, normalized reason). The groups are flushed as one
    /// line each, every flushEveryRequests requests or flushInterval, so 10,000 distinct unknown paths cost a bounded number of lines:
    /// the values inside [brackets] of a reason are replaced by [*] for the group key, the group count is capped (maxGroups, the rest go to an
    /// overflow group), and the per-group addon names and raw samples are capped.
    /// Observe never reads or writes page entries in the real cache (it may bump the epoch, S4 m1). The "would serve" figure is a simulation: a per-process set of keys that would have been stored,
    /// with the TTL. A repeat request for a key in the set within the TTL is counted as would-serve, so the figure is the hit rate the cache would
    /// have after its first (miss) request per key and per process, ignoring edits, epoch bumps and other servers.
    /// </summary>
    internal sealed class PageCacheObserveAggregator {
        //
        internal const string decisionNotEligible = "not-eligible";
        internal const string decisionWouldNotStore = "would-not-store";
        internal const string decisionWouldStore = "would-store";
        internal const string decisionWouldServe = "would-serve";
        internal const string overflowReason = "(other groups, group limit reached)";
        //
        internal const int defaultFlushEveryRequests = 1000;
        internal static readonly TimeSpan defaultFlushInterval = TimeSpan.FromMinutes(5);
        internal const int defaultMaxGroups = 500;
        internal const int defaultMaxSimulatedKeys = 5000;
        private const int maxAddonNamesPerGroup = 20;
        private const int maxSamplesPerGroup = 5;
        private const int maxReasonLength = 120;
        private const int maxSampleLength = 200;
        //
        private static readonly Regex bracketValues = new Regex(@"\[[^\[\]]*\]", RegexOptions.Compiled);
        //
        private sealed class Group {
            public string scope;
            public int pageId;
            public string decision;
            public string reason;
            public long count;
            public DateTime firstUtc;
            public DateTime lastUtc;
            public SortedSet<string> addonNames = new SortedSet<string>(StringComparer.Ordinal);
            public List<string> samples = new List<string>();
        }
        //
        private readonly object lockObject = new object();
        private readonly int flushEveryRequests;
        private readonly TimeSpan flushInterval;
        private readonly int maxGroups;
        private readonly int maxSimulatedKeys;
        private readonly Dictionary<string, Group> groups = new Dictionary<string, Group>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> simulatedStore = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private int requestsSinceFlush;
        private DateTime lastFlushUtc;
        private bool started;
        //
        public PageCacheObserveAggregator() : this(defaultFlushEveryRequests, defaultFlushInterval, defaultMaxGroups, defaultMaxSimulatedKeys) { }
        //
        public PageCacheObserveAggregator(int flushEveryRequests, TimeSpan flushInterval, int maxGroups, int maxSimulatedKeys) {
            this.flushEveryRequests = Math.Max(1, flushEveryRequests);
            this.flushInterval = flushInterval;
            this.maxGroups = Math.Max(1, maxGroups);
            this.maxSimulatedKeys = Math.Max(1, maxSimulatedKeys);
        }
        //
        //====================================================================================================
        /// <summary>
        /// The reason with the values in [brackets] replaced by [*], cut to a fixed length. This is the group key part, so a reason that
        /// carries a path, a cookie name or an addon id list does not create a group per value.
        /// </summary>
        internal static string normalizeReason(string reason) {
            if (string.IsNullOrWhiteSpace(reason)) { return "(none)"; }
            //
            // -- S4 m6: no control characters (CR, LF) from visitor text in a log line
            string result = PageCachePolicy.sanitizeForLog(reason, int.MaxValue - 1).Trim();
            if (result.Length == 0) { return "(none)"; }
            //
            // -- header-sourced doc property has the (visitor chosen) header name unbracketed
            const string headerPrefix = "header-sourced doc property";
            if (result.StartsWith(headerPrefix, StringComparison.Ordinal)) { return headerPrefix; }
            string previous;
            do {
                previous = result;
                result = bracketValues.Replace(result, "\u0001");
            } while (!string.Equals(previous, result, StringComparison.Ordinal));
            result = result.Replace("\u0001", "[*]");
            return result.Length > maxReasonLength ? result.Substring(0, maxReasonLength) : result;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Simulated serve (observe never reads or writes page entries in the real cache). Returns true when the key was already "stored" by an earlier
        /// observed request and is still inside the TTL (it would have been served). Otherwise it registers the key and returns false.
        /// </summary>
        public bool simulateServe(string scope, string key, DateTime nowUtc, int ttlSeconds) {
            string simulatedKey = $"{scope}|{key}";
            lock (lockObject) {
                if (simulatedStore.TryGetValue(simulatedKey, out DateTime storedUtc)) {
                    if (storedUtc.AddSeconds(Math.Max(0, ttlSeconds)) > nowUtc) { return true; }
                    simulatedStore[simulatedKey] = nowUtc;
                    return false;
                }
                if (simulatedStore.Count >= maxSimulatedKeys) {
                    //
                    // -- drop expired keys, if still full do not track this key (counted as would-store, never would-serve)
                    foreach (string expired in simulatedStore.Where(x => x.Value.AddSeconds(Math.Max(0, ttlSeconds)) <= nowUtc).Select(x => x.Key).ToList()) {
                        simulatedStore.Remove(expired);
                    }
                    if (simulatedStore.Count >= maxSimulatedKeys) { return false; }
                }
                simulatedStore[simulatedKey] = nowUtc;
                return false;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Count one observed request. A request with several reasons is counted once in each reason's group. Returns the log lines to
        /// write when a flush is due (empty list otherwise).
        /// </summary>
        public List<string> record(DateTime nowUtc, string scope, int pageId, string decision, IEnumerable<string> reasons, IEnumerable<string> addonNames) {
            lock (lockObject) {
                if (!started) {
                    started = true;
                    lastFlushUtc = nowUtc;
                }
                var reasonList = (reasons ?? Array.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
                if (reasonList.Count == 0) { reasonList.Add(""); }
                var names = (addonNames ?? Array.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
                foreach (string rawReason in reasonList) {
                    string reason = normalizeReason(rawReason);
                    string groupKey = $"{scope}|{pageId}|{decision}|{reason}";
                    if (!groups.TryGetValue(groupKey, out Group group)) {
                        if (groups.Count >= maxGroups) {
                            groupKey = $"{scope}|*|{decision}|{overflowReason}";
                            if (!groups.TryGetValue(groupKey, out group)) {
                                group = new Group { scope = scope, pageId = -1, decision = decision, reason = overflowReason, firstUtc = nowUtc };
                                groups[groupKey] = group;
                            }
                        } else {
                            group = new Group { scope = scope, pageId = pageId, decision = decision, reason = reason, firstUtc = nowUtc };
                            groups[groupKey] = group;
                        }
                    }
                    group.count++;
                    group.lastUtc = nowUtc;
                    foreach (string name in names) {
                        if (group.addonNames.Count < maxAddonNamesPerGroup) { group.addonNames.Add(name); }
                    }
                    string sample = PageCachePolicy.sanitizeForLog(rawReason, maxSampleLength);
                    if (sample.Length > 0 && group.samples.Count < maxSamplesPerGroup && !group.samples.Contains(sample)) { group.samples.Add(sample); }
                }
                requestsSinceFlush++;
                if (requestsSinceFlush >= flushEveryRequests || nowUtc - lastFlushUtc >= flushInterval) { return flushLocked(nowUtc); }
                return new List<string>();
            }
        }
        //
        /// <summary>
        /// Return the log lines for every group and start a new window.
        /// </summary>
        public List<string> flush(DateTime nowUtc) {
            lock (lockObject) { return flushLocked(nowUtc); }
        }
        //
        private List<string> flushLocked(DateTime nowUtc) {
            var lines = new List<string>();
            foreach (Group group in groups.Values.OrderBy(x => x.scope, StringComparer.Ordinal).ThenBy(x => x.pageId).ThenBy(x => x.decision, StringComparer.Ordinal).ThenBy(x => x.reason, StringComparer.Ordinal)) {
                lines.Add(formatLine(group));
            }
            groups.Clear();
            requestsSinceFlush = 0;
            lastFlushUtc = nowUtc;
            return lines;
        }
        //
        /// <summary>
        /// One line per group: page cache observe, app [x], page [57], decision [would-not-store], reason [...], count [n], first [utc], last [utc], addons [A; B], samples [a | b]
        /// </summary>
        private static string formatLine(Group group) {
            string page = group.pageId < 0 ? "*" : group.pageId.ToString();
            string line = $"page cache observe, app [{group.scope}], page [{page}], decision [{group.decision}], reason [{group.reason}], count [{group.count}], first [{group.firstUtc:yyyy-MM-dd HH:mm:ss}Z], last [{group.lastUtc:yyyy-MM-dd HH:mm:ss}Z]";
            if (group.addonNames.Count > 0) { line += $", unflagged addons [{string.Join("; ", group.addonNames)}]"; }
            if (group.samples.Count > 0) { line += $", samples [{string.Join(" | ", group.samples)}]"; }
            return line;
        }
    }
}
