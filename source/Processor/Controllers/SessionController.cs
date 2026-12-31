
using Contensive.BaseClasses;
using Contensive.Models.Db;
using Contensive.Exceptions;
using Contensive.Processor.Models.Domain;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using UAParser;
using static Contensive.Processor.Constants;
using static Contensive.Processor.Controllers.GenericController;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
//
namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// session context -- the identity, visit, visitor, view
    /// </summary>
    public class SessionController {
        //
        //====================================================================================================
        /// <summary>
        /// this class stores state, so it can hold a pointer to the core instance
        /// </summary>
        private CoreController core { get; set; }
        //
        //====================================================================================================
        /// <summary>
        /// the visit is the collection of pages, constructor creates default non-authenticated instance
        /// </summary>
        public VisitModel visit { get; set; }
        //
        //====================================================================================================
        /// <summary>
        /// visitor represents the browser, constructor creates default non-authenticated instance
        /// </summary>
        public VisitorModel visitor { get; set; }
        //
        //====================================================================================================
        /// <summary>
        /// user is the person at the keyboad, constructor creates default non-authenticated instance
        /// </summary>
        public PersonModel user { get; set; }
        //
        //====================================================================================================
        /// <summary>
        /// true if the session was constructed via IP+UserAgent fingerprint (no cookies, no bearer token).
        /// Fingerprinted sessions must not authenticate because the session identity is not securely established.
        /// </summary>
        public bool isFingerprintedSession { get; private set; }
        //
        //====================================================================================================
        /// <summary>
        /// true if the request had no session cookies and was identified by its Authorization header. The visit can
        /// be reused by the user's later header requests, so its cookies are not sent (see HeaderSessionPolicy).
        /// </summary>
        internal bool isHeaderSession { get; private set; }
        //
        //====================================================================================================
        /// <summary>
        /// the Authorization header credential processed while this session was initialized, or null
        /// </summary>
        internal HeaderLoginResult headerLogin { get; private set; }
        //
        //====================================================================================================
        /// <summary>
        /// The username/password logins processed in this request
        /// </summary>
        internal FormLoginHistory formLogins { get; } = new FormLoginHistory();
        //
        /// <summary>
        /// the emailed one-time codes already verified in this request
        /// </summary>
        internal OtpVerifyHistory<LoginByEmailOtpController.VerifyOtpResult> otpVerifications { get; } = new OtpVerifyHistory<LoginByEmailOtpController.VerifyOtpResult>();
        //
        /// <summary>
        /// the emailed one-time codes already sent in this request
        /// </summary>
        internal OtpSendHistory<LoginByEmailOtpController.CreateOtpResult> otpSends { get; } = new OtpSendHistory<LoginByEmailOtpController.CreateOtpResult>();
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
        //
        //====================================================================================================
        /// <summary>
        /// If the session was initialized without visit tracking, use verifyUser to initialize a user.
        /// This is called automatically when an addon references cp.user.id (e.g., CLI tasks).
        /// Creates a guest record and assigns it to the session WITHOUT promoting to Contact.
        /// The guest stays as personTypeId=Guest and createdByVisit=true so housekeeping cleans it up.
        /// </summary>
        public void verifyUser() {
            if (user.id == 0) {
                user = createGuest(core, false);
                //
                // -- assign guest to session without calling recognizeById.
                //    recognizeById promotes to Contact and creates visit/visitor records,
                //    which is wrong for non-web contexts (CLI tasks, background jobs).
                if ((visit == null) || (visit.id == 0)) {
                    visit = DbBaseModel.addEmpty<VisitModel>(core.cpParent);
                }
                if ((visitor == null) || (visitor.id == 0)) {
                    visitor = DbBaseModel.addEmpty<VisitorModel>(core.cpParent);
                }
                visit.memberId = user.id;
                visit.visitorId = visitor.id;
                visitor.memberId = user.id;
                visit.save(core.cpParent);
                visitor.save(core.cpParent);
            }
        }

        //
        //====================================================================================================
        /// <summary>
        /// userLanguage will return a valid populated language object
        /// </summary>
        /// <returns></returns>
        public LanguageModel userLanguage {
            get {
                if ((_language == null) && (user != null)) {
                    if (user.languageId > 0) {
                        //
                        // -- get user language
                        _language = DbBaseModel.create<LanguageModel>(core.cpParent, user.languageId);
                    }
                    if (_language == null) {
                        //
                        // -- try browser language if available
                        string HTTP_Accept_Language = core.webServer.getBrowserAcceptLanguage();
                        if (!string.IsNullOrEmpty(HTTP_Accept_Language)) {
                            List<LanguageModel> languageList = DbBaseModel.createList<LanguageModel>(core.cpParent, "(HTTP_Accept_Language='" + DbController.encodeSQLText( HTTP_Accept_Language ) + "')");
                            if (languageList.Count > 0) {
                                _language = languageList[0];
                            }
                        }
                    }
                    if (_language == null) {
                        //
                        // -- try default language
                        string defaultLanguageName = core.siteProperties.getText("Language", "English");
                        _language = DbBaseModel.createByUniqueName<LanguageModel>(core.cpParent, defaultLanguageName);
                    }
                    if (_language == null) {
                        //
                        // -- try english
                        _language = DbBaseModel.createByUniqueName<LanguageModel>(core.cpParent, "English");
                    }
                    if (_language == null) {
                        //
                        // -- add english to the table
                        Dictionary<string, String> defaultValues = ContentMetadataModel.getDefaultValueDict(core, LanguageModel.tableMetadata.contentName);
                        _language = LanguageModel.addDefault<LanguageModel>(core.cpParent, defaultValues);
                        _language.name = "English";
                        _language.http_Accept_Language = "en";
                        _language.save(core.cpParent);
                        user.languageId = _language.id;
                        user.save(core.cpParent);
                    }
                }
                return _language;
            }
        }
        private LanguageModel _language = null;
        //
        //====================================================================================================
        /// <summary>
        /// is this user authenticated in this visit
        /// </summary>
        public bool isAuthenticated {
            get {
                return visit.visitAuthenticated;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// The current request carries a cookie from the last request (use to detect back-button). if false, page is out of state (sequence)
        /// </summary>
        public bool visitStateOk { get; set; }
        //
        //========================================================================
        /// <summary>
        /// create a new session
        /// - set session-visit from visit-cookie
        /// - if session-visit not valid (new visit) set session-visit to new visit
        /// - set session-visit-user from link-eid
        /// - ses session-visit-user
        /// </summary>
        /// <param name="core"></param>
        /// <param name="trackVisits">When true, the session is initialized with a visit, visitor, user. Set false for background processing. 
        /// Set true for website processing when allowVisit true.
        /// When false, a visit can be configured on the fly by any application that attempts to access the cp.user.id
        /// </param>
        /// <returns></returns>
        public SessionController(CoreController core, bool trackVisits) {
            this.core = core;
            visit = new VisitModel();
            visitor = new VisitorModel();
            user = new PersonModel();
            visitStateOk = true;
            //
            // -- initialize bot detection service (idempotent, only loads data on first call)
            BotDetectionService.init(core);
            //
            logger.Trace(core.logCommonMessage + ",SessionController.create, enter-1");
            Logger.Trace( core.logCommonMessage + "," +  "SessionController.create, enter-2");
            logger.Trace($"{core.logCommonMessage},SessionController.create, enter-3");
            //
            try {
                //
                // --argument testing
                if (core.serverConfig == null) {
                    //
                    // -- application error if no server config
                    logger.Error(new GenericException("authorization context cannot be created without a server configuration."), $"{core.logCommonMessage}");
                    return;
                }
                if (core.appConfig == null) {
                    //
                    // -- no application, this is a server-only call not related to a
                    logger.Trace($"{core.logCommonMessage},app.config null, create server session");
                    return;
                }
                if (!trackVisits) {
                    //
                    // -- tracking disabled, leave visit/visitor/user as empty default models (id=0)
                    // -- on-demand initialization via verifyUser() when cp.User.Id or cp.Visit.Id is accessed
                    return;
                }
                //
                // -- load visit state from cookie
                //
                string visitCookie = getVisitCookie();
                SecurityController.TokenData visitToken = (string.IsNullOrEmpty(visitCookie)) ? new SecurityController.TokenData() : SecurityController.decodeToken(core, visitCookie);
                logger.Trace($"{core.logCommonMessage},visitCookie.id [" + visitToken.id + "]");
                if (!visitToken.id.Equals(0)) {
                    VisitModel visitTest = DbBaseModel.create<VisitModel>(core.cpParent, visitToken.id);
                    if (visitTest is not null) {
                        visit = visitTest;
                        trackVisits = true;
                        // todo - incorrect. This should be visittoken.created, token must be enhanced to support visitStateOK. consider cookie length and other effects
                        visitStateOk = (visitToken.expires - getDate(visit.lastVisitTime)).TotalSeconds < 2;
                    }
                }
                //
                // -- load visitor state from cookie
                //
                string visitorCookie = getVisitorCookie();
                var visitorToken = (string.IsNullOrEmpty(visitorCookie)) ? new SecurityController.TokenData() : SecurityController.decodeToken(core, visitorCookie);
                logger.Trace($"{core.logCommonMessage},visitorCookie.id [" + visitorToken.id + "]");
                if (!visitorToken.id.Equals(0)) {
                    VisitorModel visitorTest = DbBaseModel.create<VisitorModel>(core.cpParent, visitorToken.id);
                    if (!(visitorTest is null)) {
                        visitor = visitorTest;
                    } else {
                        //
                        // -- visitor cookie has a visitorId but the record was not found, create a new visitor
                        logger.Trace($"{core.logCommonMessage},visitor record not found for visitorToken.id [{visitorToken.id}], creating new visitor");
                        visitor = DbBaseModel.addEmpty<VisitorModel>(core.cpParent);
                    }
                }
                bool resultSessionContect_visitor_changes = false;
                bool resultSessionContext_user_changes = false;
                //
                // -- Early bearer-token resolution for cookie-less API clients.
                //    When no cookies are present, detect bearer token before creating visit/visitor
                //    so we can reuse the user's existing records instead of creating new ones each request.
                //
                PersonModel earlyResolvedUser = null;
                bool earlyBearerAuth = false;
                bool earlyBasicAuth = false;
                string earlyAuthorization = "";
                string fingerprintHash = "";
                bool fingerprintingEnabled = false;
                bool fingerprintReused = false;
                isFingerprintedSession = false;
                if ((visitor == null || visitor.id == 0) && (visit == null || visit.id == 0)) {
                    if (core.webServer?.requestHeaders != null
                        && core.webServer.requestHeaders.TryGetValue("Authorization", out string earlyAuthHeader)
                        && !string.IsNullOrWhiteSpace(earlyAuthHeader)) {
                        earlyAuthorization = earlyAuthHeader;
                        if (earlyAuthHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) {
                            earlyResolvedUser = BearerTokenAuthController.tryResolveUserByBearerToken(core, earlyAuthHeader);
                            if (earlyResolvedUser != null && earlyResolvedUser.id > 0) {
                                earlyBearerAuth = true;
                            }
                        } else if (earlyAuthHeader.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) {
                            //
                            // -- Basic authentication: validate credentials without modifying session state.
                            //    Like bearer tokens, resolve the user early so the fingerprint block is skipped
                            //    and authenticateById succeeds after visit/visitor are created.
                            earlyResolvedUser = AuthController.tryResolveUserByBasicAuth(core, earlyAuthHeader);
                            if (earlyResolvedUser != null && earlyResolvedUser.id > 0) {
                                earlyBasicAuth = true;
                            }
                        }
                        //
                        // -- if early auth resolved a user, reuse their recent header visit and its visitor. Never a
                        //    visit or visitor a browser holds (see HeaderSessionPolicy)
                        if (earlyResolvedUser != null && earlyResolvedUser.id > 0) {
                            isHeaderSession = true;
                            string oneHourAgo = DbController.encodeSQLDate(core.doc.profileStartTime.AddHours(-1));
                            var visitList = DbBaseModel.createList<VisitModel>(core.cpParent, HeaderSessionPolicy.getReusableVisitCriteria(earlyResolvedUser.id, oneHourAgo), "id desc", 1);
                            if (visitList.Count > 0) {
                                //
                                // -- the visit's visitor is loaded below
                                visit = visitList[0];
                                trackVisits = true;
                            } else {
                                //
                                // -- no current visit, keep the visitor of the user's last header visit
                                using var dtVisitor = core.db.executeQuery(HeaderSessionPolicy.lastHeaderVisitorSql, new Dictionary<string, object> { { "@memberId", earlyResolvedUser.id }, { "@name", HeaderSessionPolicy.headerVisitName } });
                                int lastVisitorId = (dtVisitor?.Rows.Count > 0) ? GenericController.getInteger(dtVisitor.Rows[0]["visitorId"]) : 0;
                                if (lastVisitorId > 0) {
                                    visitor = DbBaseModel.create<VisitorModel>(core.cpParent, lastVisitorId) ?? visitor;
                                }
                            }
                        }
                    }
                    //
                    // -- If no bearer/basic token resolved a user, try bot/spider fingerprinting for cookie-less requests.
                    //    This groups bot hits from the same IP+UserAgent into a single visitor/visit,
                    //    preventing database pollution from crawlers and background processes.
                    //    Only bot visitors that never returned a cookie are matched, and a match is reused only if
                    //    every person on it is a Bot person and the visit is a bot visit that is not authenticated.
                    //    A reused session never sends the visit or visitor cookie, so only the client that created
                    //    it can ever hold a cookie for it. Site property
                    //    "Allow Visit Fingerprinting" (default true) turns lookup and save off.
                    //
                    if (earlyResolvedUser == null && (visitor == null || visitor.id == 0) && !string.IsNullOrEmpty(core.webServer.requestRemoteIP)) {
                        isFingerprintedSession = true;
                        fingerprintingEnabled = core.siteProperties.getBoolean(sitePropertyName_AllowVisitFingerprinting, true);
                        if (fingerprintingEnabled) {
                            string userAgent = core.webServer.requestBrowser ?? "";
                            string remoteIP = core.webServer.requestRemoteIP ?? "";
                            //
                            // -- Create fingerprint from IP + User-Agent
                            //    Use hex encoding to ensure safe storage in DB text field
                            string fingerprint = $"{remoteIP}|{userAgent}";
                            using (var sha256 = SHA256.Create()) {
                                byte[] hashBytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(fingerprint));
                                fingerprintHash = BitConverter.ToString(hashBytes).Replace("-", "");
                            }
                            //
                            // -- Look for existing bot visitor with this fingerprint.
                            //    Use dynamic SQL so the SELECT is only parsed when the column exists.
                            //    A static IF COL_LENGTH check does not work because SQL Server validates
                            //    column references in both branches at parse time.
                            //    cookieSupport is NULL on a visitor that never returned a cookie (it is only written
                            //    when it changes), so NULL must count as 0 or no bot visitor ever matches.
                            string fingerprintSql = "IF COL_LENGTH('ccvisitors','fingerprint') IS NOT NULL EXEC sp_executesql N'select top 1 id,memberId,bot,cookieSupport from ccvisitors WITH (NOLOCK) where (fingerprint=@fp)and(bot=1)and(isnull(cookieSupport,0)=0) order by id desc', N'@fp nvarchar(500)', @fp=@fingerprintParam";
                            using var dt = core.db.executeQuery(fingerprintSql, new Dictionary<string, object> { { "@fingerprintParam", fingerprintHash } });
                            if (dt?.Rows.Count > 0) {
                                int existingVisitorId = GenericController.getInteger(dt.Rows[0]["id"]);
                                if (existingVisitorId > 0) {
                                    var matchedVisitor = new VisitorModel {
                                        id = existingVisitorId,
                                        memberId = GenericController.getInteger(dt.Rows[0]["memberId"]),
                                        bot = GenericController.getBoolean(dt.Rows[0]["bot"]),
                                        cookieSupport = GenericController.getBoolean(dt.Rows[0]["cookieSupport"])
                                    };
                                    //
                                    // -- candidate visit: this visitor's most recent visit if within 1 hour
                                    string oneHourAgo = DbController.encodeSQLDate(core.doc.profileStartTime.AddHours(-1));
                                    var visitList = DbBaseModel.createList<VisitModel>(core.cpParent, $"(visitorId={matchedVisitor.id})and(lastVisitTime>{oneHourAgo})", "id desc", 1);
                                    VisitModel matchedVisit = (visitList.Count > 0) ? visitList[0] : null;
                                    //
                                    // -- every person attached to the match must be a Bot person, and the visit a bot visit
                                    bool matchedVisitAuthenticated = matchedVisit?.visitAuthenticated ?? false;
                                    bool visitorMemberIsShareable = isFingerprintMemberShareable(matchedVisitor.memberId);
                                    bool visitMemberIsShareable = (matchedVisit != null) && (matchedVisit.memberId.Equals(matchedVisitor.memberId) ? visitorMemberIsShareable : isFingerprintMemberShareable(matchedVisit.memberId));
                                    bool canReuse = SessionFingerprintPolicy.canReuseFingerprintVisit(
                                        fingerprintingEnabled: fingerprintingEnabled,
                                        matchedVisitorIsBot: matchedVisitor.bot,
                                        matchedVisitorCookieSupport: matchedVisitor.cookieSupport,
                                        visitorMemberIsShareable: visitorMemberIsShareable,
                                        hasMatchedVisit: matchedVisit != null,
                                        matchedVisitIsBot: matchedVisit?.bot ?? false,
                                        matchedVisitAuthenticated: matchedVisitAuthenticated,
                                        visitMemberIsShareable: visitMemberIsShareable);
                                    if (canReuse) {
                                        visitor = matchedVisitor;
                                        fingerprintReused = true;
                                        if (matchedVisit != null) {
                                            visit = matchedVisit;
                                            trackVisits = true;
                                        }
                                    } else {
                                        //
                                        // -- refused, leave visitor and visit empty so a new visitor and visit are created
                                        logger.Info($"{core.logCommonMessage},SessionController, fingerprint match refused, new visit created. visitorId [{matchedVisitor.id}], visitId [{matchedVisit?.id ?? 0}], visitAuthenticated [{matchedVisitAuthenticated}], visitorMemberIsShareable [{visitorMemberIsShareable}], visitMemberIsShareable [{visitMemberIsShareable}]");
                                    }
                                }
                            }
                        }
                    }
                }
                //
                // -- setup session from user,visit,visitor
                //
                bool AllowOnNewVisitEvent = false;
                if (trackVisits) {
                    //
                    // -- verify session visitor
                    //
                    bool visitorNew = false;
                    if (visit != null) {
                        if ((visit.visitorId > 0) && (!visit.visitorId.Equals(visitor.id))) {
                            //
                            // -- visit.visitor overrides cookie visitor
                            VisitorModel testVisitor = DbBaseModel.create<VisitorModel>(core.cpParent, visit.visitorId);
                            if (!(testVisitor is null)) {
                                visitor = testVisitor;
                                visit.visitorId = visitor.id;
                                resultSessionContect_visitor_changes = true;
                                if (HeaderSessionPolicy.shouldSendSessionCookies(fingerprintReused: fingerprintReused, isHeaderSession: isHeaderSession)) {
                                    setVisitorCookie(core, this);
                                }
                            }
                        }
                    }
                    if ((visitor == null) || visitor.id.Equals(0)) {
                        //
                        // -- create new visitor
                        visitor = DbBaseModel.addEmpty<VisitorModel>(core.cpParent);
                        visitorNew = true;
                        resultSessionContect_visitor_changes = true;
                    }
                    //
                    // -- verify session visit
                    //
                    bool createNewVisit = false;
                    if ((visit == null) || (visit.id.Equals(0))) {
                        //
                        // -- visit record is missing, create a new visit
                        logger.Trace($"{core.logCommonMessage},visit invalid, create a new visit");
                        createNewVisit = true;
                    } else if ((visit.lastVisitTime != null) && (getDate(visit.lastVisitTime).AddHours(1) < core.doc.profileStartTime)) {
                        //
                        // -- visit has expired, create new visit
                        logger.Trace($"{core.logCommonMessage},visit expired, create new visit");
                        createNewVisit = true;
                    }
                    if (createNewVisit) {
                        visit = DbBaseModel.addEmpty<VisitModel>(core.cpParent);
                        visit.startTime = core.doc.profileStartTime;
                        if (string.IsNullOrEmpty(visit.name)) {
                            visit.name = "User";
                        }
                        visit.startTime = core.doc.profileStartTime;
                        visit.remote_addr = Regex.Replace(core.webServer.requestRemoteIP ?? "", @"[^0-9a-fA-F\.\:,\s]", "").substringSafe(0, 254);
                        //
                        // -- setup referrer
                        if (!string.IsNullOrEmpty(core.webServer.requestReferrer)) {
                            string WorkingReferer = core.webServer.requestReferrer;
                            int SlashPosition = strInstr(1, WorkingReferer, "//");
                            if ((SlashPosition != 0) && (WorkingReferer.Length > (SlashPosition + 2))) {
                                WorkingReferer = WorkingReferer.Substring(SlashPosition + 1);
                            }
                            SlashPosition = strInstr(1, WorkingReferer, "/");
                            if (SlashPosition == 0) {
                                visit.refererPathPage = "";
                                visit.http_referer = WorkingReferer.substringSafe(0, 250);
                            } else {
                                visit.refererPathPage = WorkingReferer.Substring(SlashPosition - 1).substringSafe(0, 250);
                                visit.http_referer = WorkingReferer.left(SlashPosition - 1).substringSafe(0, 250);
                            }
                        }
                        //
                        // -- setup browser using layered bot detection
                        if (string.IsNullOrEmpty(core.webServer.requestBrowser)) {
                            //
                            // Layer 1: blank browser, Blank-Browser-Bot
                            //
                            visit.name = "Blank-Browser-Bot";
                            visit.bot = true;
                            visit.mobile = false;
                            visit.browser = string.Empty;
                        } else {
                            //
                            // Layer 2: check custom bots (Contensive Site Monitor, SiteUptime, etc.)
                            string customBotName = BotDetectionService.getCustomBotName(core.webServer.requestBrowser);
                            if (!string.IsNullOrEmpty(customBotName)) {
                                visit.browser = core.webServer.requestBrowser.substringSafe(0, 254);
                                visit.name = customBotName.substringSafe(0, 100);
                                visit.bot = true;
                                visit.mobile = false;
                            }
                            //
                            // Layer 3: check browser format validation (RFC 9110) - detects monitoring tools with non-conforming user-agents
                            else if (core.siteProperties.getBoolean("Browser Format Validation", true) && !BotDetectionService.conformsToBrowserFormat(core.webServer.requestBrowser)) {
                                visit.browser = core.webServer.requestBrowser.substringSafe(0, 254);
                                visit.name = extractSimpleBotName(core.webServer.requestBrowser).substringSafe(0, 100);
                                visit.bot = true;
                                visit.mobile = false;
                            }
                            //
                            // Layer 4 & 5: UAParser + community crawler patterns (existing)
                            else {
                                ClientInfo userAgent = BotDetectionService.parse(core.webServer.requestBrowser);
                                bool isCrawler = userAgent.Device.IsSpider || BotDetectionService.isCrawler(core.webServer.requestBrowser);
                                //
                                visit.browser = core.webServer.requestBrowser.substringSafe(0, 254);
                                visit.name = (isCrawler ? userAgent.Device.Family + " " + userAgent.UA.Family : "user").substringSafe(0, 100);
                                visit.bot = isCrawler;
                                visit.mobile = isMobile(core, core.webServer.requestBrowser);
                            }
                            //
                        }
                        //
                        // -- mark visits that header requests may reuse
                        visit.name = HeaderSessionPolicy.getNewVisitName(isHeaderSession, visit.name);
                        //
                        // -- if recaptcha-v3 detected a bot, flag as bot (only sets true, never clears)
                        if (core.siteProperties.getBoolean("recaptchav3 is bot", false)) {
                            visit.bot = true;
                        }
                        //
                        // -- new visit, update the persistant visitor cookie (never for a fingerprint-reused visitor)
                        if (HeaderSessionPolicy.shouldSendSessionCookies(fingerprintReused: fingerprintReused, isHeaderSession: isHeaderSession)) {
                            setVisitorCookie(core, this);
                        }
                        //
                        // -- new visit, OnNewVisit Add-on call
                        AllowOnNewVisitEvent = true;
                    }
                    //
                    // -- visit object is valid, update details
                    visit.timeToLastHit = getInteger((core.doc.profileStartTime - getDate(visit.startTime)).TotalSeconds);
                    if (visit.timeToLastHit < 0) { visit.timeToLastHit = 0; }
                    visit.excludeFromAnalytics |= visit.bot || user.excludeFromAnalytics || user.admin || user.developer;
                    visit.pageVisits += 1;
                    visit.cookieSupport |= !string.IsNullOrEmpty(visitCookie) || !string.IsNullOrEmpty(visitorCookie);
                    visit.lastVisitTime = core.doc.profileStartTime;
                    visit.visitorNew = visitorNew;
                    visit.visitorId = visitor.id;
                    //
                    // -- if bearer or basic credentials were resolved early, authenticate now that visit/visitor exist
                    //
                    if (earlyResolvedUser != null && (earlyBearerAuth || earlyBasicAuth)) {
                        string loginMethod = earlyBearerAuth ? "bearer" : "password";
                        if (AuthController.authenticateById(core, this, earlyResolvedUser.id, loginMethod)) {
                            headerLogin = new HeaderLoginResult(earlyAuthorization, earlyResolvedUser.id, "");
                        }
                        user = this.user;
                    }
                    //
                    // -- verify user identity
                    //
                    if ((user is null) || user.id.Equals(0)) {
                        //
                        // -- authenticate from Authorization header (Bearer token or Basic credentials)
                        if (core.webServer?.requestHeaders != null && core.webServer.requestHeaders.TryGetValue("Authorization", out string authorizationHeader) && !string.IsNullOrWhiteSpace(authorizationHeader)) {
                            if (authorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) {
                                //
                                // -- bearer token authentication
                                BearerTokenAuthController.tryAuthenticateByBearerToken(core, this, authorizationHeader, out int bearerUserId);
                                headerLogin = new HeaderLoginResult(authorizationHeader, bearerUserId, "");
                                user = this.user;
                            } else if (HeaderSessionPolicy.tryParseBasicCredential(authorizationHeader, out string basicUsername, out string basicPassword)) {
                                //
                                // -- basic authentication. malformed headers are ignored and fall through to guest
                                string userErrorMessage = "";
                                bool basicSuccess = AuthController.tryAuthenticate(core, this, basicUsername, basicPassword, false, ref userErrorMessage);
                                headerLogin = new HeaderLoginResult(authorizationHeader, basicSuccess ? this.user.id : 0, userErrorMessage);
                                user = this.user;
                            }
                        }
                        //
                        // -- setup visit user if not authenticated via header
                        if ((user is null || user.id.Equals(0)) && !visit.memberId.Equals(0)) {
                            user = DbBaseModel.create<PersonModel>(core.cpParent, visit.memberId);
                        }
                        //
                        // -- new visit from a returning visitor cookie: if the site allows auto-login or auto-recognize,
                        //    reuse the visitor's known memberId instead of creating a new guest record. This prevents a
                        //    new ccMember record from being created on each new visit when the visitor cookie is valid.
                        //    Auto-login (visit.visitAuthenticated = true) is finalized later by AuthEventController.
                        if ((user is null || user.id.Equals(0)) && createNewVisit && !visitor.memberId.Equals(0)) {
                            if (core.siteProperties.allowAutoRecognize || core.siteProperties.allowAutoLogin) {
                                PersonModel recognizedUser = DbBaseModel.create<PersonModel>(core.cpParent, visitor.memberId);
                                if (recognizedUser != null && !recognizedUser.id.Equals(0)) {
                                    user = recognizedUser;
                                    visit.memberId = user.id;
                                    visit.memberNew = false;
                                }
                            }
                        }
                        //
                        // -- setup new user if nothing else
                        if ((user is null) || user.id.Equals(0)) {
                            //
                            // -- create the correct person type based on bot detection (already resolved above).
                            //    Bot visits get personTypeId=Bot so housekeeping deletes them.
                            //    Non-bot visits get personTypeId=Guest.
                            if (visit.bot && !string.IsNullOrEmpty(visit.name) && !visit.name.Equals("user", StringComparison.OrdinalIgnoreCase)) {
                                user = createPerson(core, PersonTypeEnum.Bot, visit.name, true);
                            } else {
                                user = createGuest(core, true);
                            }
                            resultSessionContext_user_changes = true;
                            //
                            visit.visitAuthenticated = false;
                            visit.memberNew = true;
                            visit.memberId = user.id;
                            //
                            visitor.memberId = user.id;
                            visitor.name = visit.name.substringSafe(0, 100);
                            resultSessionContect_visitor_changes = true;
                        }
                    }
                    //
                    // -- check for changes in session data consistency
                    //
                    if (visit.createdBy.Equals(0)) {
                        visit.createdBy = user.id;
                        visit.modifiedBy = user.id;
                    }
                    visit.memberId = user.id;
                    visit.visitorId = visitor.id;
                    //
                    // -- set visitor fields needed for tracking
                    //    only flag visitor as bot if the associated person is not a Guest or Contact.
                    //    once visitor.bot is true it stays true (sticky) to prevent a single non-bot
                    //    visit from clearing the flag on a known bot visitor.
                    if (!visitor.bot && visit.bot) {
                        if (user == null || user.id == 0 || user.personTypeId <= (int)PersonTypeEnum.Bot) {
                            visitor.bot = true;
                            resultSessionContect_visitor_changes = true;
                        }
                    }
                    if (visitor.cookieSupport != visit.cookieSupport) {
                        visitor.cookieSupport = visit.cookieSupport;
                        resultSessionContect_visitor_changes = true;
                    }

                    //
                    // -- Save anything that changed
                    //
                    visit.save(core.cpParent, 0, true);
                    if (resultSessionContect_visitor_changes) {
                        visitor.save(core.cpParent, 0, true);
                    }
                    if (resultSessionContext_user_changes) {
                        user.save(core.cpParent, 0, true);
                    }
                    //
                    // -- update visitor.lastVisitTime on every visit via direct SQL.
                    //    Runs unconditionally (not gated by resultSessionContect_visitor_changes)
                    //    because every page hit means the visitor is active.
                    //    Uses IF COL_LENGTH/EXEC to handle upgrades where the column doesn't exist yet.
                    //
                    core.db.executeNonQuery($"IF COL_LENGTH('ccvisitors','lastVisitTime') IS NOT NULL EXEC('update ccvisitors set lastVisitTime=GETDATE() where id={visitor.id}')");
                    //
                    // -- save fingerprint to visitor record via direct SQL.
                    //    This runs separately from visitor.save() because the fingerprint column
                    //    may not yet exist during the upgrade process (cc -u). Dynamic SQL via
                    //    EXEC ensures the UPDATE is only parsed when the column exists.
                    //
                    //    Only bot sessions are saved (visit.bot is resolved above for new visits),
                    //    never an authenticated visit or a real person.
                    //
                    bool userIsGuestOrBot = (user != null) && SessionFingerprintPolicy.isGuestOrBotPerson(personTypeId: user.personTypeId, isAdmin: user.admin, isDeveloper: user.developer);
                    bool saveFingerprint = SessionFingerprintPolicy.shouldSaveFingerprint(
                        fingerprintingEnabled: fingerprintingEnabled,
                        isFingerprintedSession: isFingerprintedSession,
                        hasFingerprintHash: !string.IsNullOrEmpty(fingerprintHash),
                        visitorId: visitor.id,
                        visitIsBot: visit.bot,
                        visitorIsBot: visitor.bot,
                        visitAuthenticated: visit.visitAuthenticated,
                        userIsGuestOrBot: userIsGuestOrBot);
                    if (saveFingerprint) {
                        core.db.executeNonQuery($"IF COL_LENGTH('ccvisitors','fingerprint') IS NOT NULL EXEC('update ccvisitors set fingerprint=''{fingerprintHash.Replace("'", "''")}'' where id={visitor.id}')");
                    }
                }
                //
                // -- execute onNewVisit addons
                //
                if (AllowOnNewVisitEvent) {
                    logger.Trace($"{core.logCommonMessage},execute NewVisit Event");
                    foreach (var addon in core.cacheRuntime.addonCache.getOnNewVisitAddonList()) {
                        CPUtilsBaseClass.addonExecuteContext executeContext = new() {
                            addonType = CPUtilsBaseClass.addonContext.ContextOnNewVisit,
                            errorContextMessage = "new visit event running addon  [" + addon.name + "]"
                        };
                        core.addon.execute(addon, executeContext);
                    }
                }
                //
                // -- Write Visit Cookie and exit (never for a fingerprint-reused visit)
                if (HeaderSessionPolicy.shouldSendSessionCookies(fingerprintReused: fingerprintReused, isHeaderSession: isHeaderSession)) {
                    setVisitCookie(core, this);
                }
                return;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //====================================================================================================
        /// <summary>
        /// For an explicit login (/authenticate) on a cookie-less header request: the client expects a session
        /// cookie. Give it a new visit and visitor of its own, which header requests will not reuse. Call before
        /// changing who the session is, so the header visit is not changed. The cookies are not sent until
        /// sendClientSessionCookies. Does nothing for other sessions.
        /// </summary>
        internal void startClientSession() {
            if (!isHeaderSession) { return; }
            VisitorModel clientVisitor = DbBaseModel.addEmpty<VisitorModel>(core.cpParent);
            clientVisitor.memberId = user.id;
            clientVisitor.save(core.cpParent);
            VisitModel clientVisit = DbBaseModel.addEmpty<VisitModel>(core.cpParent);
            clientVisit.name = HeaderSessionPolicy.defaultVisitName;
            clientVisit.memberId = user.id;
            clientVisit.visitorId = clientVisitor.id;
            clientVisit.visitorNew = true;
            clientVisit.visitAuthenticated = visit.visitAuthenticated;
            clientVisit.startTime = core.doc.profileStartTime;
            clientVisit.lastVisitTime = core.doc.profileStartTime;
            clientVisit.pageVisits = 1;
            clientVisit.bot = visit.bot;
            clientVisit.browser = visit.browser;
            clientVisit.mobile = visit.mobile;
            clientVisit.remote_addr = visit.remote_addr;
            clientVisit.http_referer = visit.http_referer;
            clientVisit.refererPathPage = visit.refererPathPage;
            clientVisit.excludeFromAnalytics = visit.excludeFromAnalytics;
            clientVisit.save(core.cpParent);
            visit = clientVisit;
            visitor = clientVisitor;
            isHeaderSession = false;
            isClientSessionCookiePending = true;
        }
        private bool isClientSessionCookiePending;
        //
        //====================================================================================================
        /// <summary>
        /// After a successful explicit login, send the cookies of the session made by startClientSession.
        /// Does nothing if there is none.
        /// </summary>
        internal void sendClientSessionCookies() {
            if (!isClientSessionCookiePending) { return; }
            isClientSessionCookiePending = false;
            setVisitorCookie(core, this);
            setVisitCookie(core, this);
        }
        //
        /// <summary>
        /// The prefix for visit and visitor cookes
        /// </summary>
        [Obsolete("Use cookiePrefix",false)] public string appNameCookiePrefix {
            get {
                return cookiePrefix;
            }
        }
        //
        /// <summary>
        /// The prefix for visit and visitor cookes
        /// </summary>
        public string cookiePrefix {
            get {
                string cookiePrefixWorking = core.appConfig.cookiePrefix;
                if (string.IsNullOrEmpty(cookiePrefixWorking)) {
                    //
                    // -- unset, default to legacy appName (in-memory only, migration persists via upgrade)
                    cookiePrefixWorking = core.appConfig.name;
                }
                return encodeCookieName(cookiePrefixWorking);
            }
        }
        //
        //========================================================================
        /// <summary>
        /// Create a new user record as Guest
        /// </summary>
        /// <param name="core"></param>
        /// <param name="exitWithoutSave"></param>
        /// <returns></returns>
        /// <summary>
        /// Create a new person record with the specified type. Use for visit-created records
        /// where the type is known at creation time (Bot or Guest). Sets createdByVisit=true.
        /// </summary>
        public static PersonModel createPerson(CoreController core, PersonTypeEnum personTypeId, string name, bool exitWithoutSave) {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.createPerson, enter, personTypeId={personTypeId}");
            //
            PersonModel user = DbBaseModel.addEmpty<PersonModel>(core.cpParent);
            user.createdByVisit = true;
            user.personTypeId = (int)personTypeId;
            user.name = name.substringSafe(0, 100);
            user.firstName = name.substringSafe(0, 100);
            user.createdBy = user.id;
            user.dateAdded = core.doc.profileStartTime;
            user.modifiedBy = user.id;
            user.modifiedDate = core.doc.profileStartTime;
            // 23.2.12 changed from 1 to 0 because next step is always recognize, which increments
            user.visits = 0;
            user.autoLogin = false;
            user.admin = false;
            user.developer = false;
            user.allowBulkEmail = true;
            if (!exitWithoutSave) { user.save(core.cpParent); }
            return user;
        }
        /// <summary>
        /// Create a new guest person record. Wrapper for createPerson with Guest type.
        /// </summary>
        public static PersonModel createGuest(CoreController core, bool exitWithoutSave) {
            return createPerson(core, PersonTypeEnum.Guest, "Guest", exitWithoutSave);
        }
        //
        //========================================================================
        /// <summary>
        /// true if the member attached to a fingerprint match may be shared (see SessionFingerprintPolicy.isShareableFingerprintMember).
        /// Only loads the person; the decision is in the policy. memberId 0 or a missing person returns false (fail closed).
        /// </summary>
        /// <param name="memberId"></param>
        /// <returns></returns>
        private bool isFingerprintMemberShareable(int memberId) {
            PersonModel person = (memberId > 0) ? DbBaseModel.create<PersonModel>(core.cpParent, memberId) : null;
            return SessionFingerprintPolicy.isShareableFingerprintMember(
                personFound: person is not null,
                memberId: memberId,
                personTypeId: person?.personTypeId ?? 0,
                isAdmin: person?.admin ?? false,
                isDeveloper: person?.developer ?? false);
        }
        //
        //========================================================================
        /// <summary>
        /// get the request visit cookie
        /// </summary>
        /// <returns></returns>
        public string getVisitCookie() {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.getVisitCookie, enter");
            //
            if (core.siteProperties.disableSessionCookies) { return ""; }
            return core.webServer.requestCookie(cookiePrefix + cookieNameVisit);
        }
        //
        //========================================================================
        /// <summary>
        /// get the request visit cookie
        /// </summary>
        /// <returns></returns>
        public string getVisitorCookie() {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.getVisitorCookie, enter");
            //
            if (core.siteProperties.disableSessionCookies) { return ""; }
            return core.webServer.requestCookie(cookiePrefix + cookieNameVisitor);
        }
        //
        //========================================================================
        /// <summary>
        /// sets the visit cookie based on the sessionContext (visit.id)
        /// </summary>
        /// <param name="core"></param>
        /// <param name="sessionContext"></param>
        public static void setVisitCookie(CoreController core, SessionController sessionContext) {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.setVisitCookie, enter");
            //
            if (core.siteProperties.disableSessionCookies) { return; }
            if (sessionContext.visit.id.Equals(0)) { return; }
            DateTime expirationDate = getDate(sessionContext.visit.startTime).AddMinutes(60);
            string cookieValue = SecurityController.encodeToken(core, sessionContext.visit.id, expirationDate);
            logger.Trace($"{core.logCommonMessage},set visit cookie, visitId [" + sessionContext.visit.id + "], expirationDate [" + expirationDate.ToString() + "]");
            core.webServer.addResponseCookie(sessionContext.cookiePrefix + Constants.cookieNameVisit, cookieValue);
        }
        //
        //========================================================================
        /// <summary>
        /// sets the visitor cookie based on the sessionContext
        /// </summary>
        /// <param name="core"></param>
        /// <param name="sessionContext"></param>
        public static void setVisitorCookie(CoreController core, SessionController sessionContext) {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.setVisitorCookie, enter");
            //
            if (core.siteProperties.disableSessionCookies) { return; }
            if (sessionContext.visitor.id.Equals(0)) { return; }
            DateTime expirationDate = getDate(sessionContext.visit.startTime).AddYears(1);
            string cookieValue = SecurityController.encodeToken(core, sessionContext.visitor.id, expirationDate);
            logger.Trace($"{core.logCommonMessage},set visitor cookie, visitorId [" + sessionContext.visitor.id + "], expirationDate [" + expirationDate.ToString() + "]");
            core.webServer.addResponseCookie(sessionContext.cookiePrefix + cookieNameVisitor, cookieValue, expirationDate);
        }
        //
        //========================================================================
        /// <summary>
        /// true if the user is authenticate and either an admin or a developer
        /// </summary>
        /// <param name="core"></param>
        /// <returns></returns>
        public bool isAuthenticatedAdmin() {
            try {
                //
                logger.Trace($"{core.logCommonMessage},SessionController.isAuthenticatedAdmin, enter");
                //
                return visit.visitAuthenticated && (user.admin || user.developer);
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //========================================================================
        /// <summary>
        /// true if the user is authenticated and a developoer
        /// </summary>
        /// <param name="core"></param>
        /// <returns></returns>
        public bool isAuthenticatedDeveloper() {
            try {
                //
                logger.Trace($"{core.logCommonMessage},SessionController.isAuthenticatedDeveloper, enter");
                //
                return visit.visitAuthenticated && user.developer;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //========================================================================
        /// <summary>
        /// true if the user is authenticated and has content editing rights to the content provided.
        /// </summary>
        /// <param name="core"></param>
        /// <param name="ContentName"></param>
        /// <returns></returns>
        public bool isAuthenticatedContentManager(ContentMetadataModel contentMetadata) {
            try {
                //
                logger.Trace($"{core.logCommonMessage},SessionController.isAuthenticatedContentManager, enter");
                //
                if (core.session.isAuthenticatedAdmin()) { return true; }
                if (!isAuthenticated) { return false; }
                //
                // -- for specific Content
                return PermissionController.getUserContentPermissions(core, contentMetadata).allowEdit;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                return false;
            }
        }
        //
        //========================================================================
        /// <summary>
        /// true if the user is authenticated and has content editing rights to the content provided. If the content is blank, user must be admin or developer.
        /// </summary>
        /// <param name="core"></param>
        /// <param name="ContentName"></param>
        /// <returns></returns>
        public bool isAuthenticatedContentManager(string ContentName) {
            try {
                //
                logger.Trace($"{core.logCommonMessage},SessionController.isAuthenticatedContentManager, enter");
                //
                if (core.session.isAuthenticatedAdmin()) { return true; }
                //
                if (string.IsNullOrEmpty(ContentName)) {
                    //
                    // -- for anything
                    return isAuthenticatedContentManager();
                } else {
                    //
                    // -- for specific Content
                    ContentMetadataModel cdef = ContentMetadataModel.createByUniqueName(core, ContentName);
                    return PermissionController.getUserContentPermissions(core, cdef).allowEdit;
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //========================================================================
        /// <summary>
        /// true if the user is authenticated and has content editing rights to the content provided. If the content is blank, user must be admin or developer.
        /// </summary>
        /// <param name="core"></param>
        /// <param name="ContentName"></param>
        /// <returns></returns>
        public bool isAuthenticatedContentManager() {
            try {
                //
                logger.Trace($"{core.logCommonMessage},SessionController.isAuthenticatedContentManager, enter");
                //
                if (core.session.isAuthenticatedAdmin()) { return true; }
                if (_isAuthenticatedContentManagerAnything_loaded && _isAuthenticatedContentManagerAnything_userId.Equals(user.id)) { return _isAuthenticatedContentManagerAnything; }
                //
                // -- Is a CM for any content def
                using (var csData = new CsModel(core)) {
                    string sql = ""
                        + " SELECT ccGroupRules.ContentID"
                        + " FROM ccGroupRules RIGHT JOIN ccMemberRules ON ccGroupRules.GroupId = ccMemberRules.GroupID"
                        + " WHERE ("
                            + "(ccMemberRules.memberId=" + DbController.encodeSQLNumber(user.id) + ")"
                            + " AND(ccMemberRules.active<>0)"
                            + " AND(ccGroupRules.active<>0)"
                            + " AND(ccGroupRules.ContentID Is not Null)"
                            + " AND((ccMemberRules.DateExpires is null)OR(ccMemberRules.DateExpires>" + DbController.encodeSQLDate(core.doc.profileStartTime) + "))"
                            + ")";
                    _isAuthenticatedContentManagerAnything = csData.openSql(sql);
                }
                //
                _isAuthenticatedContentManagerAnything_userId = user.id;
                _isAuthenticatedContentManagerAnything_loaded = true;
                return _isAuthenticatedContentManagerAnything;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        private bool _isAuthenticatedContentManagerAnything_loaded = false;
        private int _isAuthenticatedContentManagerAnything_userId;
        private bool _isAuthenticatedContentManagerAnything;
        //
        //====================================================================================================
        /// <summary>
        /// Checks the username and password for a new login, returns true if this can be used, returns false, and a User Error response if it can not be used
        /// </summary>
        /// <param name="core"></param>
        /// <param name="Username"></param>
        /// <param name="Password"></param>
        /// <param name="returnErrorMessage"></param>
        /// <param name="returnErrorCode"></param>
        /// <returns></returns>
        public bool isNewCredentialOK(int userId, string Username, string Password, ref string returnErrorMessage, ref int returnErrorCode) {
            try {
                //
                logger.Trace($"{core.logCommonMessage},SessionController.isNewCredentialOK enter");
                //
                bool returnOk = false;
                if (string.IsNullOrEmpty(Username)) {
                    //
                    // ----- username blank, stop here
                    returnErrorCode = 1;
                    returnErrorMessage = "A valid login requires a non-blank username.";
                } else if (string.IsNullOrEmpty(Password)) {
                    //
                    // ----- password blank, stop here
                    returnErrorCode = 4;
                    returnErrorMessage = "A valid login requires a non-blank password.";
                } else {
                    using (var csData = new CsModel(core)) {
                        if (csData.open("People", $"(id<>{userId})and(username={DbController.encodeSQLText(Username)})", "id", false, 2, "ID")) {
                            //
                            // ----- username was found, stop here
                            returnErrorCode = 3;
                            returnErrorMessage = "The username you supplied is currently in use.";
                        } else {
                            returnOk = true;
                        }
                    }
                }
                return returnOk;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// return true if the user is authenticated, and their people record is in member subcontext
        /// </summary>
        /// <returns></returns>
        public bool isAuthenticatedMember() {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.isAuthenticatedMember, enter");
            //
            var userPeopleMetadata = ContentMetadataModel.create(core, user.contentControlId);
            if (userPeopleMetadata == null) { return false; }
            if (userPeopleMetadata.name.ToLower(CultureInfo.InvariantCulture) == "members") { return true; }
            var memberMetadata = ContentMetadataModel.createByUniqueName(core, "members");
            return (memberMetadata.isParentOf(core, userPeopleMetadata.id));
        }
        //
        //========================================================================
        /// <summary>
        /// is Guest
        /// </summary>
        /// <returns></returns>
        public bool isGuest() {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.isGuest, enter");
            //
            return !isRecognized();
        }
        //
        //========================================================================
        /// <summary>
        /// Is Recognized (not new and not authenticted)
        /// </summary>
        /// <returns></returns>
        public bool isRecognized() {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.isRecognized, enter");
            //
            return !visit.memberNew;
        }
        //
        //========================================================================
        /// <summary>
        /// true if editing enabled and user is admin
        /// </summary>
        /// <returns></returns>
        public bool isEditing() {
            try {
                if (isEditingLocal != null) { return (bool)isEditingLocal; }
                //
                // -- return true if admin and editing is turned on
                if (!isAuthenticated) {
                    isEditingLocal = false;
                    return false;
                }
                bool editingSiteProperty = core.visitProperty.getBoolean("AllowEditing") || core.visitProperty.getBoolean("AllowAdvancedEditor");
                isEditingLocal = editingSiteProperty && (core.session.user.admin || core.session.user.developer);
                return (bool)isEditingLocal;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        private bool? isEditingLocal = null;
        //
        //========================================================================
        /// <summary>
        /// true if editing the content from content id. If contentId is 0, or not a valid content, return false
        /// </summary>
        /// <param name="contentId"></param>
        /// <returns></returns>
        public bool isEditing_ContentId(int contentId) {
            try {
                //
                logger.Trace($"{core.logCommonMessage},SessionController.isEditing, contentid [" + contentId + "]");
                //
                if (contentId <= 0) { return false; }
                if (!isAuthenticated) { return false; }
                string contentName = MetadataController.getContentNameByID(core, contentId);
                if (string.IsNullOrEmpty(contentName)) { return false; }
                return isEditing_ContentName(contentName);
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //========================================================================
        /// <summary>
        /// true if editing the content from content name. If contentName is blank, returns true of admin.
        /// </summary>
        /// <param name="contentName"></param>
        /// <returns></returns>
        public bool isEditing_ContentName(string contentName) {
            try {
                if (string.IsNullOrEmpty(contentName)) { return isEditing(); }
                //
                logger.Trace($"{core.logCommonMessage},SessionController.isEditing [" + contentName + "]");
                //
                // -- if empty contentid or contentName, return true if admin and editing is turned on
                if (!isAuthenticated) { return false; }
                bool editingSiteProperty = core.visitProperty.getBoolean("AllowEditing") || core.visitProperty.getBoolean("AllowAdvancedEditor");
                if (!editingSiteProperty) { return false; }
                if (editingSiteProperty && (core.session.user.admin || core.session.user.developer)) { return true; }
                //
                // -- is editing content (id or name)
                string contentNameLc = contentName.ToLowerInvariant();
                if (core.doc.contentIsEditingList.Contains(contentNameLc)) { return true; }
                if (core.doc.contentNotEditingList.Contains(contentNameLc)) { return false; }
                if (isAuthenticatedContentManager(contentNameLc)) {
                    core.doc.contentIsEditingList.Add(contentNameLc);
                    return true;
                }
                core.doc.contentNotEditingList.Add(contentNameLc);
                return false;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //========================================================================
        /// <summary>
        /// True if editing a specific content
        /// </summary>
        /// <param name="contentNameOrId"></param>
        /// <returns></returns>
        public bool isEditing(string contentNameOrId) {
            try {
                if (string.IsNullOrEmpty(contentNameOrId)) { return isEditing(); }
                if (contentNameOrId.isNumeric()) { return isEditing_ContentId(getInteger(contentNameOrId)); }
                return isEditing_ContentName(contentNameOrId);
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //========================================================================
        /// <summary>
        /// true if editing templates or advanced editing
        /// </summary>
        /// <returns></returns>
        public bool isTemplateEditing() {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.isTemplateEditing, enter");
            //
            if (!isAuthenticatedAdmin()) { return false; }
            return core.visitProperty.getBoolean("AllowTemplateEditing", false) || core.visitProperty.getBoolean("AllowAdvancedEditor", false);
        }
        //
        //========================================================================
        /// <summary>
        /// true if developer and debugging
        /// </summary>
        /// <returns></returns>
        public bool isDebugging() {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.IsDebugging, enter");
            //
            if (!isAuthenticatedDeveloper()) { return false; }
            return core.visitProperty.getBoolean("AllowDebugging", false);
        }
        //
        //========================================================================
        /// <summary>
        /// true if editing page addon lists
        /// </summary>
        /// <returns></returns>
        public bool isPageBuilderEditing() {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.isPageBuilderEditing, enter");
            //
            if (!isAuthenticatedAdmin()) { return false; }
            return core.visitProperty.getBoolean("AllowQuickEditor", false);
        }
        //
        //========================================================================
        // main_IsAdvancedEditing( ContentName )
        /// <summary>
        /// true if advanded editing
        /// </summary>
        /// <param name="ContentName"></param>
        /// <returns></returns>
        public bool isAdvancedEditing() {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.isAdvancedEditing, enter");
            //
            // -- must be authenticated to access advanced editing
            if (!isAuthenticated) { return false; }
            //
            // -- todo consider advancedEditing only for developers
            if ((!user.admin) && (!user.developer)) { return false; }
            return core.visitProperty.getBoolean("AllowAdvancedEditor");
        }
        //
        // ================================================================================================
        /// <summary>
        /// Extract a simple bot name from a user-agent string that doesn't conform to browser format.
        /// Many bots use "Mozilla/5.0 (compatible; BotName/version; ...)" format.
        /// This method first checks for a bot name inside the "compatible;" section,
        /// then falls back to taking the first token before any space or slash.
        /// Examples:
        ///   "Mozilla/5.0 (compatible; SemrushBot/7~bl; ...)" -> "SemrushBot Bot"
        ///   "Mozilla/5.0 (compatible; AhrefsBot/7.0; ...)" -> "AhrefsBot Bot"
        ///   "SiteUptime" -> "SiteUptime Bot"
        ///   "UptimeRobot/2.0" -> "UptimeRobot Bot"
        /// </summary>
        private static string extractSimpleBotName(string userAgent) {
            if (string.IsNullOrEmpty(userAgent)) {
                return "Unknown Bot";
            }
            //
            // -- check for "compatible; BotName/version" format used by many crawlers
            int compatibleIndex = userAgent.IndexOf("compatible;", StringComparison.OrdinalIgnoreCase);
            if (compatibleIndex >= 0) {
                string afterCompatible = userAgent.Substring(compatibleIndex + 11).TrimStart();
                string[] parts = afterCompatible.Split(new[] { '/', ' ', ';', ')' }, 2);
                if (parts.Length > 0 && !string.IsNullOrWhiteSpace(parts[0])) {
                    return $"{parts[0].Trim().substringSafe(0, 50)} Bot";
                }
            }
            //
            // -- fallback: take first token before any space or slash (up to 50 chars)
            string[] fallbackParts = userAgent.Split(new[] { ' ', '/' }, 2);
            string firstPart = fallbackParts.Length > 0 ? fallbackParts[0] : userAgent;
            return $"{firstPart.substringSafe(0, 50)} Bot";
        }
        //
        // ================================================================================================
        //
        public static bool isMobile(CoreController core, string browserUserAgent) {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.isMobile, enter");
            //
            Regex b = new(@"(android|bb\d+|meego).+mobile|avantgo|bada\/|blackberry|blazer|compal|elaine|fennec|hiptop|iemobile|ip(hone|od)|iris|kindle|lge |maemo|midp|mmp|mobile.+firefox|netfront|opera m(ob|in)i|palm( os)?|phone|p(ixi|re)\/|plucker|pocket|psp|series(4|6)0|symbian|treo|up\.(browser|link)|vodafone|wap|windows ce|xda|xiino", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            Regex v = new(@"1207|6310|6590|3gso|4thp|50[1-6]i|770s|802s|a wa|abac|ac(er|oo|s\-)|ai(ko|rn)|al(av|ca|co)|amoi|an(ex|ny|yw)|aptu|ar(ch|go)|as(te|us)|attw|au(di|\-m|r |s )|avan|be(ck|ll|nq)|bi(lb|rd)|bl(ac|az)|br(e|v)w|bumb|bw\-(n|u)|c55\/|capi|ccwa|cdm\-|cell|chtm|cldc|cmd\-|co(mp|nd)|craw|da(it|ll|ng)|dbte|dc\-s|devi|dica|dmob|do(c|p)o|ds(12|\-d)|el(49|ai)|em(l2|ul)|er(ic|k0)|esl8|ez([4-7]0|os|wa|ze)|fetc|fly(\-|_)|g1 u|g560|gene|gf\-5|g\-mo|go(\.w|od)|gr(ad|un)|haie|hcit|hd\-(m|p|t)|hei\-|hi(pt|ta)|hp( i|ip)|hs\-c|ht(c(\-| |_|a|g|p|s|t)|tp)|hu(aw|tc)|i\-(20|go|ma)|i230|iac( |\-|\/)|ibro|idea|ig01|ikom|im1k|inno|ipaq|iris|ja(t|v)a|jbro|jemu|jigs|kddi|keji|kgt( |\/)|klon|kpt |kwc\-|kyo(c|k)|le(no|xi)|lg( g|\/(k|l|u)|50|54|\-[a-w])|libw|lynx|m1\-w|m3ga|m50\/|ma(te|ui|xo)|mc(01|21|ca)|m\-cr|me(rc|ri)|mi(o8|oa|ts)|mmef|mo(01|02|bi|de|do|t(\-| |o|v)|zz)|mt(50|p1|v )|mwbp|mywa|n10[0-2]|n20[2-3]|n30(0|2)|n50(0|2|5)|n7(0(0|1)|10)|ne((c|m)\-|on|tf|wf|wg|wt)|nok(6|i)|nzph|o2im|op(ti|wv)|oran|owg1|p800|pan(a|d|t)|pdxg|pg(13|\-([1-8]|c))|phil|pire|pl(ay|uc)|pn\-2|po(ck|rt|se)|prox|psio|pt\-g|qa\-a|qc(07|12|21|32|60|\-[2-7]|i\-)|qtek|r380|r600|raks|rim9|ro(ve|zo)|s55\/|sa(ge|ma|mm|ms|ny|va)|sc(01|h\-|oo|p\-)|sdk\/|se(c(\-|0|1)|47|mc|nd|ri)|sgh\-|shar|sie(\-|m)|sk\-0|sl(45|id)|sm(al|ar|b3|it|t5)|so(ft|ny)|sp(01|h\-|v\-|v )|sy(01|mb)|t2(18|50)|t6(00|10|18)|ta(gt|lk)|tcl\-|tdg\-|tel(i|m)|tim\-|t\-mo|to(pl|sh)|ts(70|m\-|m3|m5)|tx\-9|up(\.b|g1|si)|utst|v400|v750|veri|vi(rg|te)|vk(40|5[0-3]|\-v)|vm40|voda|vulc|vx(52|53|60|61|70|80|81|83|85|98)|w3c(\-| )|webc|whit|wi(g |nc|nw)|wmlb|wonu|x700|yas\-|your|zeto|zte\-", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            if (string.IsNullOrEmpty(browserUserAgent) || browserUserAgent.Length < 4) { return false; }
            return (b.IsMatch(browserUserAgent) || v.IsMatch(browserUserAgent.Substring(0, 4)));
        }
        //
        // ================================================================================================
        //
        public string getAuthoringStatusMessage(bool RecordEditLocked, string main_EditLockName, DateTime main_EditLockExpires) {
            //
            logger.Trace($"{core.logCommonMessage},SessionController.getAuthoringStatusMessage, enter");
            //
            if (!RecordEditLocked) { return Msg_WorkflowDisabled; }
            //
            // ----- site does not support workflow authoring
            string result = strReplace(Msg_EditLock, "<EDITNAME>", main_EditLockName);
            result = strReplace(result, "<EDITEXPIRES>", main_EditLockExpires.ToString());
            result = strReplace(result, "<EDITEXPIRESMINUTES>", getText(getInteger((main_EditLockExpires - core.doc.profileStartTime).TotalMinutes)));
            result += "<br>" + Msg_WorkflowDisabled;
            return result;
        }
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }
}