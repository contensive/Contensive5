
using Contensive.Processor.Controllers;
using NLog;
using System;
using System.Data;
using static Contensive.Processor.Controllers.GenericController;

namespace Contensive.Processor.Addons.Housekeeping {
    /// <summary>
    /// Housekeep page view summary records (ccViewingSummary / "Page View Summary").
    /// Aggregates ccviewings per page per day so dashboard widgets can query summary data
    /// instead of scanning the full viewings table.
    /// </summary>
    public static class ViewingSummaryClass {
        //
        // static logger
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        //
        //====================================================================================================
        /// <summary>
        /// execute hourly tasks
        /// </summary>
        /// <param name="core"></param>
        public static void executeHourlyTasks(HouseKeepEnvironmentModel env) {
            try {
                //
                env.log("Housekeep, executeHourlyTasks, ViewingSummary");
                //
            } catch (Exception ex) {
                logger.Error(ex, $"{env.core.logCommonMessage}");
                LogController.logAlarm(env.core, "Housekeep, exception, ex [" + ex + "]");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Daily tasks - delete viewing summary records older than the configured retention period
        /// (site property "ArchiveViewingSummaryAgeDays", default 730 days / 2 years).
        /// </summary>
        public static void executeDailyTasks(HouseKeepEnvironmentModel env) {
            try {
                //
                env.log("Housekeep, executeDailyTasks, ViewingSummary");
                //
                // -- delete old records by DateNumber (OADate encoding, used by current code)
                int archiveDateNumber = getInteger(env.viewingSummaryArchiveDate.ToOADate());
                env.log($"Deleting viewing summary records with DateNumber < {archiveDateNumber} (older than {env.viewingSummaryArchiveAgeDays} days)");
                {
                    int recordsAffected = 0;
                    int totalDeleted = 0;
                    int cnt = 0;
                    do {
                        env.core.db.sqlCommandTimeout = 180;
                        env.core.db.executeNonQuery($"delete top (1000) from ccViewingSummary where DateNumber<{archiveDateNumber}", ref recordsAffected);
                        totalDeleted += recordsAffected;
                        cnt++;
                    } while ((recordsAffected != 0) && (cnt < 100));
                    env.log($"ViewingSummary DateNumber delete complete, {totalDeleted} records deleted in {cnt} batches");
                }
                //
                // -- delete old records by dateAdded (catches legacy records that used a different DateNumber encoding)
                string archiveDateSql = DbController.encodeSQLDate(env.viewingSummaryArchiveDate);
                env.log($"Deleting viewing summary records with dateAdded < {archiveDateSql}");
                {
                    int recordsAffected = 0;
                    int totalDeleted = 0;
                    int cnt = 0;
                    do {
                        env.core.db.sqlCommandTimeout = 180;
                        env.core.db.executeNonQuery($"delete top (1000) from ccViewingSummary where dateAdded<{archiveDateSql}", ref recordsAffected);
                        totalDeleted += recordsAffected;
                        cnt++;
                    } while ((recordsAffected != 0) && (cnt < 100));
                    env.log($"ViewingSummary dateAdded delete complete, {totalDeleted} records deleted in {cnt} batches");
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{env.core.logCommonMessage}");
                LogController.logAlarm(env.core, $"Housekeep, exception, ex [{ex}]");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Find the first date missing a daily page-view summary then summarize from that date
        /// through yesterday. Modeled after VisitSummaryClass.updateVisitSummary().
        /// </summary>
        public static void updateViewingSummary(HouseKeepEnvironmentModel env) {
            try {
                //
                env.log("Housekeep, viewingsummary");
                //
                // -- walk dates from oldestVisitSummaryWeCareAbout to yesterday,
                //    find the first date missing a daily (TimeDuration=24) summary
                DateTime oldestDate = env.oldestVisitSummaryWeCareAbout;
                DateTime yesterday = env.yesterday;
                int oldestDateNumber = getInteger(oldestDate.ToOADate());
                //
                // -- query existing daily summary DateNumbers in ascending order
                string sql = $"select distinct DateNumber from ccViewingSummary where TimeDuration=24 and DateNumber>={oldestDateNumber} order by DateNumber";
                env.core.db.sqlCommandTimeout = 180;
                DateTime summaryStartDate = yesterday;
                using (var csData = new CsModel(env.core)) {
                    csData.openSql(sql);
                    DateTime datePtr = oldestDate;
                    while (datePtr <= yesterday) {
                        int expectedDateNumber = getInteger(datePtr.ToOADate());
                        if (!csData.ok()) {
                            //
                            // -- ran out of summary records, this date is missing
                            summaryStartDate = datePtr;
                            break;
                        }
                        int foundDateNumber = csData.getInteger("DateNumber");
                        if (expectedDateNumber < foundDateNumber) {
                            //
                            // -- gap found, this date is missing
                            summaryStartDate = datePtr;
                            break;
                        }
                        if (expectedDateNumber == foundDateNumber) {
                            csData.goNext();
                        }
                        datePtr = datePtr.AddDays(1).Date;
                    }
                }
                //
                // -- summarize from the missing date through yesterday
                if (summaryStartDate <= yesterday) {
                    env.log($"Housekeep, viewingsummary, summarizing from [{summaryStartDate:d}] to [{yesterday:d}]");
                    pageViewSummary(env, summaryStartDate, yesterday.AddDays(1), oldestDate);
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{env.core.logCommonMessage}");
                LogController.logAlarm(env.core, "Housekeep, exception, ex [" + ex + "]");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Summarize page views per day. For each day in the range, run a single aggregate query
        /// against ccviewings joined to ccvisits, then upsert one summary record per page.
        /// </summary>
        private static void pageViewSummary(HouseKeepEnvironmentModel env, DateTime startDate, DateTime endDate, DateTime oldestVisitSummaryWeCareAbout) {
            try {
                DateTime periodStart = startDate;
                if (periodStart < oldestVisitSummaryWeCareAbout) {
                    periodStart = oldestVisitSummaryWeCareAbout;
                }
                DateTime periodDatePtr = periodStart.Date;
                while (periodDatePtr < endDate) {
                    int dateNumber = getInteger(periodDatePtr.ToOADate());
                    int timeNumber = 0;
                    int hourDuration = 24;
                    DateTime dateStart = periodDatePtr.Date;
                    DateTime dateEnd = periodDatePtr.AddDays(1).Date;
                    string dateStartSql = DbController.encodeSQLDate(dateStart);
                    string dateEndSql = DbController.encodeSQLDate(dateEnd);
                    //
                    // -- delete existing summaries for this date to avoid duplicates
                    env.core.db.sqlCommandTimeout = 180;
                    env.core.db.executeNonQuery($"delete from ccViewingSummary where TimeDuration={hourDuration} and DateNumber={dateNumber}");
                    //
                    // -- aggregate all page views for this day in a single query
                    string sql = "select"
                        + " h.recordid as PageId"
                        + ",h.pagetitle as PageTitle"
                        + ",count(h.id) as PageViews"
                        + $",sum(case when (v.visitAuthenticated<>0) then 1 else 0 end) as AuthenticatedPageViews"
                        + $",sum(case when (v.mobile<>0) then 1 else 0 end) as MobilePageViews"
                        + $",sum(case when (v.bot<>0) then 1 else 0 end) as BotPageViews"
                        + $",sum(case when ((v.CookieSupport=0)or(v.CookieSupport is null)) then 1 else 0 end) as NoCookiePageViews"
                        + " from ccviewings h"
                        + " left join ccvisits v on h.visitid=v.id"
                        + $" where (h.recordid<>0)"
                        + $" and(h.dateadded>={dateStartSql})"
                        + $" and(h.dateadded<{dateEndSql})"
                        + " and((h.ExcludeFromAnalytics is null)or(h.ExcludeFromAnalytics=0))"
                        + " and((v.ExcludeFromAnalytics is null)or(v.ExcludeFromAnalytics=0))"
                        + " group by h.recordid,h.pagetitle";
                    env.core.db.sqlCommandTimeout = 180;
                    bool hasRows = false;
                    using (DataTable dt = env.core.db.executeQuery(sql)) {
                        if (dt?.Rows != null && dt.Rows.Count > 0) {
                            hasRows = true;
                            foreach (DataRow row in dt.Rows) {
                                int pageId = getInteger(row["PageId"]);
                                string pageTitle = getText(row["PageTitle"]);
                                int pageViews = getInteger(row["PageViews"]);
                                int authenticatedPageViews = getInteger(row["AuthenticatedPageViews"]);
                                int mobilePageViews = getInteger(row["MobilePageViews"]);
                                int botPageViews = getInteger(row["BotPageViews"]);
                                int noCookiePageViews = getInteger(row["NoCookiePageViews"]);
                                //
                                string summaryName = $"{hourDuration} hr summary for {DateTime.FromOADate(dateNumber).ToShortDateString()} {timeNumber}:00, {pageTitle}";
                                if (string.IsNullOrEmpty(pageTitle)) {
                                    string pageName = MetadataController.getRecordName(env.core, "page content", pageId);
                                    summaryName = $"{hourDuration} hr summary for {DateTime.FromOADate(dateNumber).ToShortDateString()} {timeNumber}:00, {pageName}";
                                    pageTitle = pageName;
                                }
                                using (var csPVS = new CsModel(env.core)) {
                                    csPVS.insert("Page View Summary");
                                    if (csPVS.ok()) {
                                        csPVS.set("name", summaryName);
                                        csPVS.set("DateNumber", dateNumber);
                                        csPVS.set("TimeNumber", timeNumber);
                                        csPVS.set("TimeDuration", hourDuration);
                                        csPVS.set("PageViews", pageViews);
                                        csPVS.set("PageID", pageId);
                                        csPVS.set("PageTitle", pageTitle);
                                        csPVS.set("AuthenticatedPageViews", authenticatedPageViews);
                                        csPVS.set("NoCookiePageViews", noCookiePageViews);
                                        csPVS.set("MobilePageViews", mobilePageViews);
                                        csPVS.set("BotPageViews", botPageViews);
                                    }
                                }
                            }
                        }
                    }
                    if (!hasRows) {
                        //
                        // -- no viewings for this day, insert a zero-count marker so we know the date was processed
                        using (var csPVS = new CsModel(env.core)) {
                            csPVS.insert("Page View Summary");
                            if (csPVS.ok()) {
                                csPVS.set("name", $"{hourDuration} hr summary for {DateTime.FromOADate(dateNumber).ToShortDateString()} {timeNumber}:00");
                                csPVS.set("DateNumber", dateNumber);
                                csPVS.set("TimeNumber", timeNumber);
                                csPVS.set("TimeDuration", hourDuration);
                                csPVS.set("PageViews", 0);
                                csPVS.set("PageID", 0);
                                csPVS.set("PageTitle", "");
                                csPVS.set("AuthenticatedPageViews", 0);
                                csPVS.set("NoCookiePageViews", 0);
                                csPVS.set("MobilePageViews", 0);
                                csPVS.set("BotPageViews", 0);
                            }
                        }
                    }
                    periodDatePtr = periodDatePtr.AddDays(1);
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{env.core.logCommonMessage}");
                LogController.logAlarm(env.core, "Housekeep, exception, ex [" + ex + "]");
                throw;
            }
        }
        //
    }
}
