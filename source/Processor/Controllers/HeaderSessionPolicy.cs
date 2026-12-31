using System;
using System.Text;
//
namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// Pure decision rules for sessions authenticated by an Authorization header (Bearer or Basic) on a request
    /// without session cookies. Such a session reuses the user's recent visit, so it must be a visit that no
    /// browser holds, or could hold, a cookie for: it is marked by visit name and its cookies are never sent.
    /// The name is used because no other field separates it: a browser's visit can be authenticated and still
    /// have cookieSupport=0 (before its second hit).
    /// No database or core access here so it can be unit tested.
    /// This file is also compiled into ProcessorTests (linked source) because Processor is strong-named.
    /// </summary>
    internal static class HeaderSessionPolicy {
        /// <summary>ccvisits.name of a visit created for a cookie-less header authenticated request</summary>
        internal const string headerVisitName = "Header Authentication";
        /// <summary>visit name used when a browser visit's detected name would look like the header marker</summary>
        internal const string defaultVisitName = "user";
        /// <summary>visitor of the user's newest header visit. Parameters @memberId and @name</summary>
        internal const string lastHeaderVisitorSql = "select top 1 visitorId from ccvisits where memberId=@memberId and name=@name order by id desc";
        //
        //====================================================================================================
        /// <summary>
        /// criteria for the header visit a cookie-less header request may reuse
        /// </summary>
        /// <param name="userId">the user resolved from the header</param>
        /// <param name="oldestHitSqlDate">SQL encoded date, visits last hit before this have expired</param>
        internal static string getReusableVisitCriteria(int userId, string oldestHitSqlDate)
            => $"(memberId={userId})and(name='{headerVisitName}')and(lastVisitTime>{oldestHitSqlDate})";
        //
        //====================================================================================================
        /// <summary>
        /// name for a new visit. Only header sessions get the marker: a bot name is taken from the User-Agent,
        /// so a client could otherwise choose it.
        /// </summary>
        /// <param name="isHeaderSession">cookie-less request authenticated by its Authorization header</param>
        /// <param name="detectedName">name from bot and browser detection</param>
        internal static string getNewVisitName(bool isHeaderSession, string detectedName) {
            if (isHeaderSession) { return headerVisitName; }
            bool looksLikeMarker = string.Equals(detectedName?.Trim(), headerVisitName, StringComparison.OrdinalIgnoreCase);
            return looksLikeMarker ? defaultVisitName : detectedName;
        }
        //
        //====================================================================================================
        /// <summary>
        /// true if the visit and visitor cookies may be sent to the client for this request
        /// </summary>
        /// <param name="fingerprintReused">see SessionFingerprintPolicy.shouldSendSessionCookies</param>
        /// <param name="isHeaderSession">the visit may be reused by later header requests, no client may hold it</param>
        internal static bool shouldSendSessionCookies(bool fingerprintReused, bool isHeaderSession)
            => !isHeaderSession && SessionFingerprintPolicy.shouldSendSessionCookies(fingerprintReused);
        //
        //====================================================================================================
        /// <summary>
        /// true if both values are the same Authorization credential (same scheme and value)
        /// </summary>
        internal static bool isSameCredential(string authorization, string otherAuthorization) {
            if (string.IsNullOrWhiteSpace(authorization) || string.IsNullOrWhiteSpace(otherAuthorization)) { return false; }
            string[] first = authorization.Trim().Split(new[] { ' ' }, 2);
            string[] second = otherAuthorization.Trim().Split(new[] { ' ' }, 2);
            if (first.Length != 2 || second.Length != 2) { return false; }
            return string.Equals(first[0], second[0], StringComparison.OrdinalIgnoreCase)
                && string.Equals(first[1].Trim(), second[1].Trim(), StringComparison.Ordinal);
        }
        //
        //====================================================================================================
        /// <summary>
        /// decode "Basic base64(username:password)", UTF-8, split at the first colon. False if it is not a Basic
        /// header, is not base64, or has no username before a colon.
        /// </summary>
        internal static bool tryParseBasicCredential(string authorization, out string username, out string password) {
            username = "";
            password = "";
            if (authorization == null || !authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) { return false; }
            string decoded;
            try {
                decoded = Encoding.UTF8.GetString(Convert.FromBase64String(authorization.Substring(6).Trim()));
            } catch (FormatException) {
                return false;
            }
            int colonPos = decoded.IndexOf(':');
            if (colonPos <= 0) { return false; }
            username = decoded.Substring(0, colonPos);
            password = decoded.Substring(colonPos + 1);
            return true;
        }
    }
    //
    //====================================================================================================
    /// <summary>
    /// What session initialization did with the request's Authorization header. Later steps of the same request
    /// use it so the credential is verified, logged and counted only once.
    /// </summary>
    internal sealed class HeaderLoginResult {
        internal HeaderLoginResult(string authorization, int userId, string userErrorMessage) {
            this.authorization = authorization;
            this.userId = userId;
            this.userErrorMessage = userErrorMessage;
        }
        /// <summary>the header value that was processed</summary>
        internal string authorization { get; }
        /// <summary>the user logged in, 0 if the login failed</summary>
        internal int userId { get; }
        /// <summary>message for the caller if the login failed</summary>
        internal string userErrorMessage { get; }
        /// <summary>true if the header logged the user in</summary>
        internal bool success => userId > 0;
        /// <summary>
        /// true if the default authentication handled this login, so the "authentication event" is not thrown.
        /// Only a successful Basic login; a Bearer request throws the event, as it always has.
        /// </summary>
        internal bool isHandledByDefaultAuthentication => success && authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase);
        /// <summary>true if this is the result for the given credential</summary>
        internal bool covers(string otherAuthorization) => HeaderSessionPolicy.isSameCredential(authorization, otherAuthorization);
    }
}
