using System;
using System.Collections.Generic;
using System.Linq;
//
namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// Pure decision rules for verifying an emailed one-time code.
    /// No database or core access here so it can be unit tested.
    /// This file is also compiled into ProcessorTests (linked source) because Processor is strong-named.
    /// </summary>
    internal static class OtpVerifyPolicy {
        /// <summary>
        /// wrong guesses allowed per code, if the site does not set its own limit
        /// </summary>
        internal const int defaultMaxVerifyAttempts = 5;
        /// <summary>
        /// codes sent to one email address per hour, if the site does not set its own limit
        /// </summary>
        internal const int defaultMaxSendsPerHour = 5;
        /// <summary>
        /// codes requested from one IP address per hour, if the site does not set its own limit
        /// </summary>
        internal const int defaultMaxSendsPerIpPerHour = 10;
        //
        //====================================================================================================
        /// <summary>
        /// The limit to use. A saved value that is blank (read as 0), 0 or negative is the default, so a limit cannot be switched off by accident.
        /// </summary>
        /// <param name="savedLimit">the site property value</param>
        /// <param name="defaultLimit"></param>
        internal static int getLimit(int savedLimit, int defaultLimit)
            => savedLimit > 0 ? savedLimit : defaultLimit;
        //
        //====================================================================================================
        /// <summary>
        /// The login form type to process. If email code login is off, a posted email code form is ignored (blank), and the normal login form is shown.
        /// </summary>
        /// <param name="formType">the posted form type</param>
        /// <param name="allowLoginByEmailOtp">the site allows email code login</param>
        /// <param name="otpFormTypes">the form types of email code login</param>
        internal static string getAllowedFormType(string formType, bool allowLoginByEmailOtp, IEnumerable<string> otpFormTypes)
            => !allowLoginByEmailOtp && otpFormTypes.Contains(formType) ? "" : formType;
        //
        //====================================================================================================
        /// <summary>
        /// true if a code may still be compared with this guess. A limit of 0 or less is no limit, but a saved limit goes through getLimit first and is never 0
        /// </summary>
        /// <param name="attemptNumber">guesses against the code, including this one</param>
        /// <param name="maxAttempts"></param>
        internal static bool isWithinLimit(int attemptNumber, int maxAttempts)
            => maxAttempts <= 0 || attemptNumber <= maxAttempts;
        //
        //====================================================================================================
        /// <summary>
        /// judge one guess
        /// </summary>
        /// <param name="countedCodes">the email's active codes, each with this guess already counted</param>
        /// <param name="submittedCode"></param>
        /// <param name="maxAttempts"></param>
        /// <param name="matchedId">the code to use, when the outcome is accept, else 0</param>
        internal static OtpGuessOutcome evaluate(IReadOnlyCollection<OtpCandidate> countedCodes, string submittedCode, int maxAttempts, out int matchedId) {
            matchedId = 0;
            var matches = countedCodes.Where(code => !string.IsNullOrEmpty(submittedCode) && string.Equals(code.otp, submittedCode, StringComparison.Ordinal)).ToList();
            var usable = matches.Where(code => isWithinLimit(code.attemptNumber, maxAttempts)).OrderByDescending(code => code.id).FirstOrDefault();
            if (usable != null) {
                matchedId = usable.id;
                return OtpGuessOutcome.accept;
            }
            if (matches.Count > 0) { return OtpGuessOutcome.matchedCodeLimitReached; }
            bool allExhausted = countedCodes.Count > 0 && !countedCodes.Any(code => isWithinLimit(code.attemptNumber, maxAttempts));
            return allExhausted ? OtpGuessOutcome.allCodesLimitReached : OtpGuessOutcome.wrongCode;
        }
    }
    //
    //====================================================================================================
    internal enum OtpGuessOutcome {
        /// <summary>the right code, within its limit</summary>
        accept,
        /// <summary>the right code, but it has had too many guesses</summary>
        matchedCodeLimitReached,
        /// <summary>not a code, and none of the active codes can be guessed any more</summary>
        allCodesLimitReached,
        /// <summary>not a code</summary>
        wrongCode
    }
    //
    //====================================================================================================
    /// <summary>
    /// an active code with the number of the guess being judged
    /// </summary>
    internal sealed class OtpCandidate {
        internal OtpCandidate(int id, string otp, int attemptNumber) {
            this.id = id;
            this.otp = otp;
            this.attemptNumber = attemptNumber;
        }
        internal int id { get; }
        internal string otp { get; }
        internal int attemptNumber { get; }
    }
    //
    //====================================================================================================
    /// <summary>
    /// The codes already verified in this request. A page with two login widgets processes one submit twice.
    /// Held by the session, never persisted.
    /// </summary>
    internal sealed class OtpVerifyHistory<TResult> {
        private readonly Dictionary<(string email, string code), TResult> results = new Dictionary<(string email, string code), TResult>();
        internal void add(string email, string code, TResult result) => results[(email ?? "", code ?? "")] = result;
        internal bool tryGet(string email, string code, out TResult result) => results.TryGetValue((email ?? "", code ?? ""), out result);
    }
    //
    //====================================================================================================
    /// <summary>
    /// The code requests already handled in this request, one per email. A page with two login forms (for example
    /// the page's form and the tool panel's) processes one click twice, and only the first may send a code.
    /// Held by the session, never persisted.
    /// </summary>
    internal sealed class OtpSendHistory<TResult> {
        private readonly Dictionary<string, TResult> results = new Dictionary<string, TResult>(StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// run send for the first call for this email, and return its result to every later call
        /// </summary>
        internal TResult once(string email, Func<TResult> send) {
            string key = (email ?? "").Trim();
            if (results.TryGetValue(key, out TResult earlier)) { return earlier; }
            TResult result = send();
            results[key] = result;
            return result;
        }
    }
}
