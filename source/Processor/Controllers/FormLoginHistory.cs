using System;
using System.Collections.Generic;
using System.Linq;
//
namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// The username/password logins already processed in this request. One form submit reaches the login code
    /// more than once (the authentication event at startup, then each login form on the page), and must be
    /// verified, logged and counted only once. Held by the session, never persisted.
    /// No database or core access here so it can be unit tested.
    /// This file is also compiled into ProcessorTests (linked source) because Processor is strong-named.
    /// </summary>
    internal sealed class FormLoginHistory {
        private readonly List<FormLoginResult> results = new List<FormLoginResult>();
        //
        internal void add(FormLoginResult result) => results.Add(result);
        //
        /// <summary>
        /// the result that answers this attempt without processing it again, or null if it must be processed
        /// </summary>
        /// <param name="username">the username as submitted, not sanitized</param>
        /// <param name="password"></param>
        /// <param name="passwordRequired">false if this attempt may use no-password mode</param>
        /// <param name="authenticatedUserId">the user authenticated in the session now, 0 if none</param>
        internal FormLoginResult find(string username, string password, bool passwordRequired, int authenticatedUserId)
            => results.LastOrDefault(result => result.covers(username, password, passwordRequired, authenticatedUserId));
    }
    //
    //====================================================================================================
    /// <summary>
    /// The outcome of one processed username/password login
    /// </summary>
    internal sealed class FormLoginResult {
        internal FormLoginResult(string username, string password, bool passwordRequired, int userId, string userErrorMessage, string docUserError) {
            this.username = username ?? "";
            this.password = password ?? "";
            this.passwordRequired = passwordRequired;
            this.userId = userId;
            this.userErrorMessage = userErrorMessage;
            this.docUserError = docUserError;
        }
        private readonly string username;
        private readonly string password;
        private readonly bool passwordRequired;
        private readonly string userErrorMessage;
        /// <summary>the user logged in, 0 if the login failed</summary>
        internal int userId { get; }
        /// <summary>a message the login added to the document's user errors, empty if none</summary>
        internal string docUserError { get; }
        /// <summary>true if the login succeeded</summary>
        internal bool success => userId > 0;
        //
        /// <summary>
        /// true if this result is also the answer for the attempt. A success only while that user is still logged
        /// in. A failure unless the attempt is allowed more (no-password mode) than the one that failed.
        /// </summary>
        internal bool covers(string otherUsername, string otherPassword, bool otherPasswordRequired, int authenticatedUserId) {
            if (!string.Equals(username, otherUsername ?? "", StringComparison.Ordinal)) { return false; }
            if (!string.Equals(password, otherPassword ?? "", StringComparison.Ordinal)) { return false; }
            if (success) { return authenticatedUserId == userId; }
            return otherPasswordRequired || !passwordRequired;
        }
        //
        /// <summary>
        /// the message for a later attempt this result covers. An empty password may have been processed in
        /// no-password mode; a form that requires a password answers that it is missing.
        /// </summary>
        internal string getUserErrorMessage(string otherPassword, bool otherPasswordRequired) {
            bool missingPassword = !success && !passwordRequired && otherPasswordRequired && username.Length > 0 && string.IsNullOrEmpty(otherPassword);
            return missingPassword ? "Password is required." : userErrorMessage;
        }
    }
}
