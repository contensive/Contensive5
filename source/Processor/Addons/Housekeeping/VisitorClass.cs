
using Contensive.Processor.Controllers;
using NLog;
using System;

namespace Contensive.Processor.Addons.Housekeeping {
    /// <summary>
    /// Housekeep this content
    /// </summary>
    public static class VisitorClass {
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
                env.log("Housekeep, executeHourlyTasks, Visitor");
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
        /// execute Daily Tasks
        /// </summary>
        /// <param name="core"></param>
        /// <param name="env"></param>
        public static void executeDailyTasks(HouseKeepEnvironmentModel env) {
            try {
                //
                env.log("Housekeep, visitors");
                //
                // -- delete bot visitors (no CRM value)
                {
                    env.log("Deleting bot visitors.");
                    //
                    int recordsAffected = 0;
                    int cnt = 0;
                    do {
                        env.core.db.sqlCommandTimeout = 180;
                        env.core.db.executeNonQuery("delete top (1000) from ccvisitors where bot>0", ref recordsAffected);
                        cnt++;
                    } while ((recordsAffected != 0) && (cnt < 100));
                }
                //
                // -- delete no-cookie visitors older than 2 days (after summarizing window)
                if (env.archiveDeleteNoCookie) {
                    env.log("Deleting visitors from visits with no cookie support older than Midnight, Two Days Ago");
                    string sql = "delete from ccvisitors from ccvisitors r,ccvisits v where r.id=v.visitorid and(v.CookieSupport=0)and(v.LastVisitTime<DATEADD(day,-2,CAST(GETDATE() AS DATE)))";
                    env.core.db.sqlCommandTimeout = 180;
                    env.core.db.executeNonQuery(sql);
                }
                {
                    //
                    // -- delete visitors with no activity past the archive age (uses lastVisitTime on visitor record)
                    string visitorArchiveDateSql = DbController.encodeSQLDate(env.visitorArchiveDate);
                    env.log($"Deleting visitors with lastVisitTime before [{visitorArchiveDateSql}].");
                    //
                    int recordsAffected = 0;
                    int cnt = 0;
                    do {
                        env.core.db.sqlCommandTimeout = 180;
                        env.core.db.executeNonQuery($"delete top (1000) from ccvisitors where lastVisitTime is not null and lastVisitTime<{visitorArchiveDateSql}", ref recordsAffected);
                        cnt++;
                    } while ((recordsAffected != 0) && (cnt < 100));
                }
                {
                    //
                    // -- delete legacy visitors with null lastVisitTime and no remaining visits
                    //    These are pre-upgrade records that never got lastVisitTime set and whose visits have been purged.
                    //    Over time this shrinks to zero as all active visitors get their lastVisitTime updated.
                    env.log("Deleting legacy visitors with null lastVisitTime and no remaining visits.");
                    //
                    int recordsAffected = 0;
                    int cnt = 0;
                    do {
                        env.core.db.sqlCommandTimeout = 180;
                        env.core.db.executeNonQuery("delete top (1000) from ccvisitors from ccvisitors r left join ccvisits v on v.visitorid=r.id where r.lastVisitTime is null and v.id is null", ref recordsAffected);
                        cnt++;
                    } while ((recordsAffected != 0) && (cnt < 100));
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{env.core.logCommonMessage}");
                LogController.logAlarm(env.core, "Housekeep, exception, ex [" + ex + "]");
                throw;
            }
        }
    }
}