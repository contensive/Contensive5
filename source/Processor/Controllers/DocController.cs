
using Contensive.BaseClasses;
using Contensive.Models.Db;
using Contensive.Processor.Models.Domain;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using static Contensive.Processor.Constants;

namespace Contensive.Processor.Controllers {
    /// <summary>
    /// persistence for the document under construction
    /// </summary>
    public class DocController {
        //
        //====================================================================================================
        /// <summary>
        /// constructor
        /// </summary>
        /// <param name="core"></param>
        public DocController(CoreController core) {
            this.core = core;
            //
            errorList = [];
            pageController = new();
            wysiwygAddonList = [];
        }
        //
        //====================================================================================================
        /// <summary>
        /// if true, this doc should not be followed (typically http docs)
        /// Defaults to domain.noFollow but can be overridden
        /// </summary>
        /// <returns></returns>
        public bool noFollow {
            get {
                if (noFollow_local != null) { return (bool)noFollow_local; }
                if (core?.domain == null) { return false; }
                noFollow_local = core.domain.noFollow;
                return (bool)noFollow_local;
            }
            set {
                noFollow_local = value;
            }
        }
        private bool? noFollow_local = null;
        //
        //====================================================================================================
        /// <summary>
        /// parent object
        /// </summary>
        private readonly CoreController core;
        //
        //====================================================================================================
        /// <summary>
        /// this documents unique guid (created on the fly)
        /// </summary>
        public string docGuid {
            get {
                if(_docGuid!=null) { return _docGuid; }
                _docGuid = GenericController.getGUID();
                return _docGuid;
            }
        }
        private string _docGuid;
        //
        //====================================================================================================
        /// <summary>
        /// boolean that tracks if the current document is html. set true if any addon executed is set htmlDocument=true. When true, the initial addon executed is returned in the html wrapper (html with head)
        /// If no addon executed is an html addon, the result is returned as-is.
        /// </summary>
        public bool isHtml { get; set; } = false;
        //
        //====================================================================================================
        /// <summary>
        /// head tags, script tags, style tags, etc
        /// </summary>
        public List<CPDocBaseClass.HtmlAssetClass> htmlAssetList { get; set; } = [];
        //
        //====================================================================================================
        /// <summary>
        /// list of classes to be added to the body tag, added with space delimiter
        /// </summary>
        public List<string> bodyClassList { get; set; } = [];
        //
        //====================================================================================================
        /// <summary>
        /// list of styles to be added to the body tag, added with semicolon delimiter
        /// </summary>
        public List<string> bodyStyleList { get; set; } = [];
        //
        //====================================================================================================
        /// <summary>
        /// head structured data list, rendered before other head tags
        /// </summary>
        public List<HtmlMetaClass> htmlMetaContent_StructuredData { get; set; } = [];
        //
        //====================================================================================================
        /// <summary>
        /// head meta tag list (convert to list object)
        /// </summary>
        public List<HtmlMetaClass> htmlMetaContent_OtherTags { get; set; } = [];
        //
        //====================================================================================================
        /// <summary>
        /// html title elements
        /// </summary>
        public List<HtmlMetaClass> htmlMetaContent_TitleList { get; set; } = [];
        //
        //====================================================================================================
        /// <summary>
        /// html meta description
        /// </summary>
        public List<HtmlMetaClass> htmlMetaContent_Description { get; set; } = [];
        //
        //====================================================================================================
        /// <summary>
        /// html meta keywords
        /// </summary>
        public List<HtmlMetaClass> htmlMetaContent_KeyWordList { get; set; } = [];
        //
        //====================================================================================================
        /// <summary>
        /// if this document is composed of page content records and templates, this object provides supporting properties and methods
        /// </summary>
        public PageManagerController pageController { get; }
        //
        //====================================================================================================
        /// <summary>
        /// Anything that needs to be written to the Page during main_GetClosePage
        /// </summary>
        public string htmlForEndOfBody { get; set; } = "";
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public Dictionary<CPHtml5BaseClass.EditorContentType, string> wysiwygAddonList { get; set; }
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public int editWrapperCnt { get; set; } = 0;
        //
        //====================================================================================================
        /// <summary>
        /// The accumulated body built as each component adds elements. Available to addons at onBodyEnd. Can be used to create addon filters
        /// </summary>
        public string body { get; set; } = "";
        //
        //====================================================================================================
        /// <summary>
        /// querystring required to return to the current state (perform a refresh)
        /// </summary>
        public string refreshQueryString { get; set; } = "";
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public int redirectContentID { get; set; } = 0;
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public int redirectRecordID { get; set; } = 0;
        //
        //====================================================================================================
        /// <summary>
        /// when true (default), stream is buffered until page is done
        /// </summary>
        public bool outputBufferEnabled { get; set; } = true;
        //
        //====================================================================================================
        /// <summary>
        /// Message - when set displays in an admin hint box in the page
        /// </summary>
        public string adminWarning { get; set; } = "";
        //
        //====================================================================================================
        /// <summary>
        /// PageID that goes with the warning
        /// </summary>
        public int adminWarningPageID { get; set; } = 0;
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public int checkListCnt { get; set; } = 0;
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public int inputDateCnt { get; set; } = 0;
        //
        //====================================================================================================
        //
        internal List<CacheInputSelectClass> inputSelectCache { get; set; } = new List<CacheInputSelectClass>();
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public int formInputTextCnt { get; set; } = 0;
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public string quickEditCopy { get; set; } = "";
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public string bodyContent { get; set; } = "";
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public int landingPageID { get; set; } = 0;
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public string redirectLink { get; set; } = "";
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public string redirectReason { get; set; } = "";
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public bool redirectBecausePageNotFound { get; set; } = false;
        //
        //====================================================================================================
        /// <summary>
        /// exceptions collected during document construction
        /// </summary>
        internal List<string> errorList { get; set; }
        //
        //====================================================================================================
        /// <summary>
        /// user errors collected during this document
        /// </summary>
        internal List<string> userErrorList { get; set; } = new List<string>();
        //
        //====================================================================================================
        /// <summary>
        /// Page cache: number of errors logged during this request (LogController.log at Error or Fatal, which includes cp.Site.ErrorReport,
        /// cp.Log.Error and cp.Log.Fatal, and the exception swallow sites in the render path). A render with errors is never stored in the page cache.
        /// Bookkeeping only; it does not change behaviour. Kept separate from errorList so LinkForwardAutoInsert is unaffected.
        /// Errors logged directly through NLog elsewhere are not counted (design 6.2.2, D5).
        /// </summary>
        public int pageCacheErrorCount { get; internal set; }
        //
        //====================================================================================================
        /// <summary>
        /// Page cache: true when WebServerController.redirect was called during this request (any overload, including the
        /// guard paths that return a "Redirecting to" message without setting a redirect). A render after a redirect call is never stored.
        /// </summary>
        public bool pageCacheRedirectCalled { get; internal set; }
        //
        //====================================================================================================
        /// <summary>
        /// Page cache: count one error for this request.
        /// </summary>
        internal void pageCacheCountError() {
            pageCacheErrorCount++;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Page cache: true between the lookup (RouteController, after the staging gate) and the store decision, for an eligible request
        /// in mode on or observe. While armed, detectors record block reasons and AddonController.execute records every addon id.
        /// Never true in mode off.
        /// </summary>
        public bool pageCacheArmed { get; internal set; }
        //
        //====================================================================================================
        /// <summary>
        /// Page cache: the reasons recorded by the detectors and cp.Doc.BlockPageCache while armed (distinct, at most pageCacheMaxBlockReasons).
        /// Any reason means the render is not stored.
        /// </summary>
        public List<string> pageCacheBlockReasons { get; } = new List<string>();
        //
        /// <summary>
        /// Page cache: the block reasons joined with "; ", or empty when none
        /// </summary>
        public string pageCacheBlockReason => string.Join("; ", pageCacheBlockReasons);
        /// <summary>
        /// Page cache (F2): the reasons of the last store decision (all failing store conditions, including "addons not page cache safe [ids]"),
        /// kept for logs and tests. Empty until afterRender has decided.
        /// </summary>
        public List<string> pageCacheStoreReasons { get; } = new List<string>();
        //
        private const int pageCacheMaxBlockReasons = 20;
        private const int pageCacheMaxBlockReasonLength = 256;
        //
        //====================================================================================================
        /// <summary>
        /// Page cache: record a reason this render must not be stored. Does nothing unless armed.
        /// </summary>
        internal void pageCacheBlock(string reason) {
            if (!pageCacheArmed) { return; }
            //
            // -- S4 m6: reasons reach the logs and may carry visitor or addon text (cookie and header names)
            if (string.IsNullOrEmpty(reason)) { reason = "blocked"; }
            //
            // -- F3: name the innermost addon running when the detector fired (core code inside an addon is attributed to that addon),
            // -- so observe data and tests show which addon read per-request data. Same text in observe and on.
            AddonModel runningAddon = (addonExecutionStack.Count > 0) ? addonExecutionStack.Peek() : null;
            if (runningAddon != null) { reason = $"{reason} in addon [{runningAddon.id}]"; }
            reason = PageCachePolicy.sanitizeForLog(reason, pageCacheMaxBlockReasonLength);
            if (string.IsNullOrEmpty(reason)) { reason = "blocked"; }
            if (pageCacheBlockReasons.Count >= pageCacheMaxBlockReasons) { return; }
            if (pageCacheBlockReasons.Contains(reason)) { return; }
            pageCacheBlockReasons.Add(reason);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Page cache (S0 C1): every addon id passed to AddonController.execute while armed, including repeats, dependencies and addons that
        /// already ran before the lookup (OnNewVisit). The store rule requires every id to be pageCacheSafe in the addon cache.
        /// </summary>
        public HashSet<int> pageCacheAddonIds { get; } = new HashSet<int>();
        //
        //====================================================================================================
        /// <summary>
        /// Page cache (S0 C2): true when the real request path (core.webServer.requestPathPage) is exactly the link alias of the page
        /// the route dictionary selected, with no redirect, replacement or recursion. Set in RouteController.tryExecuteRouteDictionary.
        /// </summary>
        public bool pageCacheCanonicalRoute { get; internal set; }
        //
        /// <summary>
        /// Page cache: the page id of the link alias that set pageCacheCanonicalRoute. The rendered page must be this page.
        /// </summary>
        public int pageCacheCanonicalPageId { get; internal set; }
        //
        //====================================================================================================
        /// <summary>
        /// Page cache: set in mode on while armed. PageManagerController leaves the per-visit cookie-test script out of the render
        /// so it is never in a stored body; PageCacheController injects it per response instead (step 8).
        /// </summary>
        public bool pageCacheSkipCookieTest { get; internal set; }
        //
        /// <summary>
        /// Page cache: true when PageManagerController skipped the cookie-test script because of pageCacheSkipCookieTest
        /// </summary>
        public bool pageCacheCookieTestSkipped { get; internal set; }
        //
        //====================================================================================================
        /// <summary>
        /// Page cache: true when this response was served from the page cache
        /// </summary>
        public bool pageCacheHit { get; internal set; }
        //
        /// <summary>
        /// Page cache: what the page cache did with this request, for the render profiler. Empty in mode off.
        /// Mode on: hit, stored, not-stored, store-failed, not-eligible. Mode observe: not-eligible, would-store, would-serve, would-not-store.
        /// </summary>
        public string pageCacheOutcome { get; internal set; } = "";
        //
        //====================================================================================================
        /// <summary>
        /// Page cache: true when this request must bump the page cache epoch at the end of the request (for example a clipboard paste, S0 C10)
        /// </summary>
        public bool pageCacheEpochBumpRequested { get; internal set; }
        //
        //====================================================================================================
        /// <summary>
        /// Page cache (S0 C9): the route type that executeRoute dispatched to from the route dictionary (admin or remote method), so
        /// CoreController.dispose does not need to re-derive it. Empty for page routes.
        /// </summary>
        public string pageCacheRouteType { get; internal set; } = "";
        //
        //====================================================================================================
        /// <summary>
        /// Page cache: the state of the current request between lookup and store (mode, key, epoch read at lookup, request decision,
        /// response header count at lookup). Null when the request was not eligible.
        /// </summary>
        internal PageCacheRequestState pageCacheState { get; set; }
        //
        //====================================================================================================
        /// <summary>
        /// List of test points displayed on debug footer
        /// </summary>
        public string testPointMessage { get; set; } = "";
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public bool visitPropertyAllowDebugging { get; set; }
        //
        //====================================================================================================
        /// <summary>
        /// if true, send main_TestPoint messages to the stream
        /// </summary>
        internal Stopwatch appStopWatch { get; set; } = Stopwatch.StartNew();
        //
        //====================================================================================================
        /// <summary>
        /// set in constructor
        /// </summary>
        public DateTime profileStartTime { get; set; }
        //
        //====================================================================================================
        /// <summary>
        /// turn on in script -- use to write /debug.log in content files for whatever is needed
        /// </summary>
        public bool allowDebugLog { get; set; }
        //
        //====================================================================================================
        /// <summary>
        /// used so error reporting can not call itself
        /// </summary>
        public bool blockExceptionReporting { get; set; }
        //
        //====================================================================================================
        /// <summary>
        /// when false, routines should not add to the output and immediately exit
        /// </summary>
        public bool continueProcessing { get; set; }
        //
        //====================================================================================================
        /// <summary>
        /// doc persistent list of addons that have added to metadata to the head (title, etc) to prevent duplicate metadata
        /// </summary>
        internal List<int> addonIdList_AddedMetedata { get; set; } = new List<int>();
        //
        //====================================================================================================
        /// <summary>
        /// If ContentId in this list, they are not a content manager
        /// </summary>
        internal List<int> contentAccessRights_NotList { get; set; } = new List<int>();
        //
        //====================================================================================================
        /// <summary>
        /// If ContentId in this list, they are a content manager
        /// </summary>
        internal List<int> contentAccessRights_List { get; set; } = new List<int>();
        //
        //====================================================================================================
        /// <summary>
        /// If in _List, test this for allowAdd
        /// </summary>
        internal List<int> contentAccessRights_AllowAddList { get; set; } = new List<int>();
        //
        //====================================================================================================
        /// <summary>
        /// If in _List, test this for allowDelete
        /// </summary>
        internal List<int> contentAccessRights_AllowDeleteList { get; set; } = new List<int>();
        //
        //====================================================================================================
        /// <summary>
        /// list of content names that have been verified editable by this user
        /// </summary>
        internal List<string> contentIsEditingList { get; set; } = new List<string>();
        //
        //====================================================================================================
        /// <summary>
        /// list of content names verified that this user CAN NOT edit
        /// </summary>
        internal List<string> contentNotEditingList { get; set; } = new List<string>();
        //
        //====================================================================================================
        /// <summary>
        /// Dictionary of addons running to track recursion, addonId and count of recursive entries. When executing an addon, check if it is in the list, if so, check if the recursion count is under the limit (addonRecursionDepthLimit). If not add it or increment the count. On exit, decrement the count and remove if 0.
        /// </summary>
        internal Dictionary<int, int> addonDeveloperRecursionCount { get; set; } = new Dictionary<int, int>();
        //
        //====================================================================================================
        /// <summary>
        /// Addons executed during this document. Used to verify if an addon dependency has already rrun
        /// </summary>
        internal List<int> addonsExecuted { get; set; } = new();

        //
        //====================================================================================================
        /// <summary>
        /// The stack of addons as they are currently running. The bottom is the first addon ran (the root). the top is the current addon.
        /// </summary>
        public Stack<AddonModel> addonExecutionStack { get; set; } = new Stack<AddonModel>();
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public int addonInstanceCnt { get; set; } = 0;
        //
        //====================================================================================================
        /// <summary>
        /// Email Block List - these are people who have asked to not have email sent to them from this site, Loaded ondemand by csv_GetEmailBlockList
        /// </summary>
        public string emailBlockListStore { get; set; } = "";
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        public bool emailBlockListStoreLoaded { get; set; }
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        internal string landingLink {
            get {
                if (_landingLink == "") {
                    _landingLink = core.siteProperties.getText("SectionLandingLink", "/" + core.siteProperties.serverPageDefault);
                    _landingLink = GenericController.convertLinkToShortLink(_landingLink, core.webServer.requestDomain, core.appConfig.cdnFileUrl);
                    _landingLink = GenericController.encodeVirtualPath(_landingLink, core.appConfig.cdnFileUrl, appRootPath, core.webServer.requestDomain);
                }
                return _landingLink;
            }
        }
        private string _landingLink = "";
        //
        //====================================================================================================
        /// <summary>
        /// 
        /// </summary>
        /// <param name="PageID"></param>
        /// <param name="UsedIDList"></param>
        /// <returns></returns>
        internal int getPageDynamicLink_GetTemplateID(int PageID, string UsedIDList) {
            int result = 0;
            try {
                int ParentID = 0;
                int templateId = 0;
                using (var csData = new CsModel(core)) {
                    if (csData.openRecord("Page Content", PageID, "TemplateID,ParentID")) {
                        templateId = csData.getInteger("TemplateID");
                        ParentID = csData.getInteger("ParentID");
                    }
                }
                //
                // Chase page tree to main_Get templateid
                if (templateId == 0 && ParentID != 0) {
                    if (!GenericController.isInDelimitedString(UsedIDList, ParentID.ToString(), ",")) {
                        result = getPageDynamicLink_GetTemplateID(ParentID, UsedIDList + "," + ParentID);
                    }
                }
                return result;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Add name/value to refresh query string
        /// </summary>
        /// <param name="Name"></param>
        /// <param name="Value"></param>
        public void addRefreshQueryString(string Name, string Value = "") {
            try {
                if (Name.Equals("bid", StringComparison.InvariantCultureIgnoreCase) && !core.webServer.requestPage.Equals(core.siteProperties.serverPageDefault, StringComparison.InvariantCultureIgnoreCase)) {
                    //
                    // -- special case, only allow bid if the page equals the defaultpage
                    return;
                }
                if (Name.IndexOf("=") + 1 > 0) {
                    //
                    // -- legacy case, name is in name=value format
                    string[] temp = Name.Split('=');
                    refreshQueryString = GenericController.modifyQueryString(core.doc.refreshQueryString, temp[0], temp[1], true);
                } else {
                    refreshQueryString = GenericController.modifyQueryString(core.doc.refreshQueryString, Name, Value, true);
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }

        }
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }

    //
    /// <summary>
    /// 
    /// </summary>
    public class HtmlMetaClass {
        /// <summary>
        /// the description, title, etc.
        /// </summary>
        public string content { get; set; }
        /// <summary>
        /// message used during debug to show where the asset came from
        /// </summary>
        public string addedByMessage { get; set; }
    }
}

