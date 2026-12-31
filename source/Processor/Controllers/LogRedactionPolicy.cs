using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
//
namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// Which request values may be written to a log, or saved with a page view (ccviewings).
    /// No database or core access here so it can be unit tested.
    /// This file is also compiled into ProcessorTests (linked source) because Processor is strong-named.
    /// </summary>
    internal static class LogRedactionPolicy {
        internal const string redacted = "(not logged)";
        /// <summary>names containing any of these hold a secret. Headers and server variables are included</summary>
        private static readonly string[] secretNameParts = { "password", "passwd", "passphrase", "authorization", "cookie", "token", "secret", "apikey", "api-key", "api_key" };
        /// <summary>names that hold a secret, matched whole. confirm is the repeated password on the set-password form. all_http and all_raw are every header in one value</summary>
        private static readonly string[] secretNames = { "otp", "eid", "pwd", "confirm", "all_http", "all_raw" };
        /// <summary>a value containing any of these, for example a query string or url, carries a secret</summary>
        private static readonly string[] secretValueParts = { "password=", "token=", "tokenkey=" };
        /// <summary>an eid parameter in a query string or url. Matched as a whole name, because pageid= and siteid= also end in eid=</summary>
        private static readonly Regex eidParameter = new Regex(@"(^|[^a-z0-9_])eid=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        //
        //====================================================================================================
        /// <summary>
        /// the value to write to a log for a request property
        /// </summary>
        internal static string getLogValue(string name, string value) {
            if (string.IsNullOrEmpty(value)) { return value ?? ""; }
            string key = (name ?? "").Trim();
            bool isSecret = secretNames.Any(secretName => key.Equals(secretName, StringComparison.OrdinalIgnoreCase))
                || secretNameParts.Any(part => key.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0)
                || secretValueParts.Any(part => value.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0)
                || eidParameter.IsMatch(value);
            return isSecret ? redacted : value;
        }
        //
        //====================================================================================================
        /// <summary>
        /// a copy of a posted form with its secrets replaced. The posted form itself is not changed
        /// </summary>
        internal static Dictionary<string, string> getLogForm(IEnumerable<KeyValuePair<string, string>> form) {
            var result = new Dictionary<string, string>();
            if (form == null) { return result; }
            foreach (KeyValuePair<string, string> field in form) {
                result[field.Key] = getLogValue(field.Key, field.Value);
            }
            return result;
        }
    }
}
