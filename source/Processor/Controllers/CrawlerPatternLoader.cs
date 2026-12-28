using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// Creates the crawler regex list from the text of crawler-user-agents.json.
    /// No core, file or log access, so it can be tested on its own.
    /// </summary>
    internal static class CrawlerPatternLoader {
        //
        /// <summary>
        /// Do not add RegexOptions.Compiled. There are over 1,500 patterns and each is used about once per new visit,
        /// so compiling them costs about 1 second on the first browser request after an app start and is no faster after that.
        /// </summary>
        private const RegexOptions patternOptions = RegexOptions.IgnoreCase;
        //
        private static readonly TimeSpan matchTimeout = TimeSpan.FromMilliseconds(100);
        //
        //====================================================================================================
        /// <summary>
        /// Create one regex for each entry with a pattern. Invalid patterns are skipped and reported to onInvalidPattern.
        /// </summary>
        /// <param name="json">The content of crawler-user-agents.json</param>
        /// <param name="onInvalidPattern">Called with the pattern and the exception for each pattern that is not a valid regex</param>
        /// <returns></returns>
        internal static List<Regex> load(string json, Action<string, Exception> onInvalidPattern) {
            var patterns = new List<Regex>();
            var entries = JsonConvert.DeserializeObject<List<CrawlerEntry>>(json);
            if (entries == null) { return patterns; }
            foreach (var entry in entries) {
                if (string.IsNullOrEmpty(entry?.pattern)) { continue; }
                try {
                    patterns.Add(new Regex(entry.pattern, patternOptions, matchTimeout));
                } catch (Exception ex) {
                    onInvalidPattern(entry.pattern, ex);
                }
            }
            return patterns;
        }
        //
        //====================================================================================================
        /// <summary>
        /// JSON model for entries in crawler-user-agents.json
        /// </summary>
        private class CrawlerEntry {
            public string pattern { get; set; }
        }
    }
}
