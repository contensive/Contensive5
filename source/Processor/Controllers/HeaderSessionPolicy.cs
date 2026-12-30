using System;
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
    }
}
