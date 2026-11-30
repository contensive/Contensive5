
using System;
using System.Data;
using NLog;
using NLog.Config;
using System.Collections.Generic;
using NLog.AWS.Logger;
using System.Globalization;
using Contensive.BaseClasses;
using Contensive.Models.Db;
//
namespace Contensive.Processor.Controllers {
    //
    //====================================================================================================
    /// <summary>
    /// static class controller
    /// nlog: http://nlog-project.org/
    /// base configuration from: https://brutaldev.com/post/logging-setup-in-5-minutes-with-nlog
    /// example: https://betterstack.com/community/guides/logging/how-to-start-logging-with-nlog/
    /// </summary>
    public static class LogController {
        //
        // static logger
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        ////
        ////=============================================================================
        ///// <summary>
        ///// configure target "aws" for AWS CloudWatch
        ///// </summary>
        ///// <param name="core"></param>
        //public static void awsConfigure(CoreController core) {
        //    if (core.serverConfig == null) { return; }
        //    if (string.IsNullOrWhiteSpace(core.serverConfig.awsCloudWatchLogGroup)) { return; }
        //    var awsTarget = new AWSTarget {
        //        Layout = "${longdate}|${level:uppercase=true}|${callsite}|${message}",
        //        LogGroup = core.serverConfig.awsCloudWatchLogGroup,
        //        Region = core.serverConfig.awsRegionName,
        //        Credentials = new Amazon.Runtime.BasicAWSCredentials(core.secrets.awsAccessKey, core.secrets.awsSecretAccessKey),
        //        LogStreamNamePrefix = core.appConfig.name,
        //        LogStreamNameSuffix = "NLog",
        //        MaxQueuedMessages = 5000
        //    };
        //    var config = new LoggingConfiguration();
        //    config.AddTarget("aws", awsTarget);
        //    config.LoggingRules.Add(new LoggingRule("*", LogLevel.Trace, awsTarget));
        //    LogManager.Configuration = config;
        //}
        //
        //=============================================================================
        /// <summary>
        /// Convert internal logLevels to NLog, decoupling log levels so we don't expose NLog classes
        /// </summary>
        /// <param name="level"></param>
        /// <returns></returns>
        public static NLog.LogLevel getNLogLogLevel(BaseClasses.CPLogBaseClass.LogLevel level) {
            //
            // -- decouple NLog types from internal enum
            return level switch {
                CPLogBaseClass.LogLevel.Trace => LogLevel.Trace,
                CPLogBaseClass.LogLevel.Debug => LogLevel.Debug,
                CPLogBaseClass.LogLevel.Warn => LogLevel.Warn,
                CPLogBaseClass.LogLevel.Error => LogLevel.Error,
                CPLogBaseClass.LogLevel.Fatal => LogLevel.Fatal,
                _ => LogLevel.Info,
            };
        }
        //
        //=============================================================================
        /// <summary>
        /// log any level with NLOG without messageLine formatting. Only use in extreme cases where the application environment is not stable.
        /// </summary>
        /// <param name="messageLine"></param>
        /// <param name="level"></param>
        public static void logShortLine(string messageLine, BaseClasses.CPLogBaseClass.LogLevel level) {
            try {
                logger.Log(typeof(LogController), new LogEventInfo(getNLogLogLevel(level), logger.Name, messageLine));
            } catch (Exception) {
                // -- throw away errors in error-handling
            }
        }
        //
        //=============================================================================
        /// <summary>
        /// Log all levels if configured, else log errors and above
        /// </summary>
        /// <param name="core"></param>
        /// <param name="message"></param>
        /// <param name="level"></param>
        public static void log(CoreController core, string message, BaseClasses.CPLogBaseClass.LogLevel level) {
            try {
                //
                // -- page cache: count errors for this request (a render with errors is never stored)
                if (level == BaseClasses.CPLogBaseClass.LogLevel.Error || level == BaseClasses.CPLogBaseClass.LogLevel.Fatal) { core?.doc.pageCacheCountError(); }
                string messageLine = core.logCommonMessage + "," + message;
                logger.Log(typeof(LogController), new LogEventInfo(getNLogLogLevel(level), logger.Name, messageLine));
            } catch (Exception) {
                // -- throw away errors in error-handling
            }
        }
        //
        //================================================================================================
        /// <summary>
        /// An error that also appends a log file in the /alarms folder in program files. The diagnostic monitor should signal a fail.
        /// </summary>
        /// <param name="core"></param>
        /// <param name="cause"></param>
        public static void logAlarm(CoreController core, string cause) {
            log(core, "logAlarm: " + cause, BaseClasses.CPLogBaseClass.LogLevel.Fatal);
            //
            // -- set off alarm
            DateTime now = DateTime.Now;
            core.programDataFiles.appendFile("Alarms/" + now.Year.ToString("0000", CultureInfo.InvariantCulture) + now.Month.ToString("00", CultureInfo.InvariantCulture) + now.Day.ToString("00", CultureInfo.InvariantCulture) + "-alarms.log", "\r\n" + core.logCommonMessage + ", [" + cause + "]");
        }
        //
        //=====================================================================================================
        /// <summary>
        /// add activity about a user to the site's activity log for content managers to review
        /// </summary>
        /// <param name="core"></param>
        /// <param name="subject"></param>
        /// <param name="activityDetails"></param>
        /// <param name="activityUserId"></param>
        /// <param name="activityType">Free text activity type string, e.g. "Online Visit", "Email To". Use ActivityLogModel.ActivityTypeNames constants.</param>
        /// <param name="dateScheduled"></param>
        /// <param name="duration"></param>
        /// <param name="scheduledStaffId"></param>
        public static int addActivityScheduled(CoreController core, string subject, string activityDetails, int activityUserId, string activityType, DateTime dateScheduled, int duration, int scheduledStaffId) {
            try {
                ActivityLogModel log = DbBaseModel.addDefault<ActivityLogModel>(core.cpParent);
                log.name = (subject == null) ? "" : subject;
                log.dateCanceled = null;
                log.dateCompleted = null;
                log.dateScheduled = dateScheduled;
                log.duration = duration;
                log.link = "";
                log.memberId = activityUserId;
                log.message = string.IsNullOrEmpty(activityDetails) ? "" : activityDetails;
                log.activityType = string.IsNullOrEmpty(activityType) ? ActivityLogModel.ActivityTypeNames.OnlineVisit : activityType;
#pragma warning disable CS0612 // Type or member is obsolete
                log.typeId = 0;
#pragma warning restore CS0612
                log.scheduledStaffId = scheduledStaffId;
                log.visitId = (core?.session?.visit == null) ? 0 : core.session.visit.id;
                log.visitorId = (core?.session?.visitor == null) ? 0 : core.session.visitor.id;
                log.save(core.cpParent);
                return log.id;
            } catch (Exception ex) {
                log(core, $"exception [{ex}]", BaseClasses.CPLogBaseClass.LogLevel.Error);
                return 0;
            }
        }
        //
        //=====================================================================================================
        /// <summary>
        /// add activity about a user to the site's activity log for content managers to review.
        /// This overload accepts a legacy int typeId and converts it to the string activityType.
        /// </summary>
        [Obsolete("Use overload with string activityType instead.", false)]
        public static int addActivityScheduled(CoreController core, string subject, string activityDetails, int activityUserId, int typeId, DateTime dateScheduled, int duration, int scheduledStaffId) {
            return addActivityScheduled(core, subject, activityDetails, activityUserId, activityTypeFromId(typeId), dateScheduled, duration, scheduledStaffId);
        }
        //
        //=====================================================================================================
        /// <summary>
        /// add online-visit activity about a user to the site's activity log for content managers to review.
        /// This overload is for an activity scheduled for the future
        /// </summary>
        [Obsolete("Use overload with string activityType instead.", false)]
        public static int addActivityScheduled(CoreController core, string subject, string activityDetails, int activityUserId, DateTime dateScheduled, int duration, int scheduledStaffId) {
            return addActivityScheduled(core, subject, activityDetails, activityUserId, ActivityLogModel.ActivityTypeNames.OnlineVisit, dateScheduled, duration, scheduledStaffId);
        }
        //
        //=====================================================================================================
        /// <summary>
        /// add activity about a completed user record edit to the site.
        /// This overload is for an activity that occured (not one scheduled for the future)
        /// </summary>
        public static int addActivityCompletedEdit(CoreController core, string subject, string activityDetails, int activityUserId) {
            return addActivityCompleted(core, subject, activityDetails, activityUserId, ActivityLogModel.ActivityTypeNames.ContactUpdate);
        }
        //
        //=====================================================================================================
        /// <summary>
        /// add activity about a completed user visit to the site.
        /// This overload is for an activity that occured (not one scheduled for the future)
        /// </summary>
        public static int addActivityCompletedVisit(CoreController core, string subject, string activityDetails, int activityUserId) {
            return addActivityCompleted(core, subject, activityDetails, activityUserId, ActivityLogModel.ActivityTypeNames.OnlineVisit);
        }
        //
        //=====================================================================================================
        /// <summary>
        /// add activity about a user to the site's activity log.
        /// This overload is for an activity that occured (not one scheduled for the future)
        /// </summary>
        /// <param name="core"></param>
        /// <param name="subject">Brief text to expand on the activity type, like "filled out online form". This will be the name field.</param>
        /// <param name="activityDetails">Any details that need to be saved, like if this was an online form filled out, this is what the user submitted.</param>
        /// <param name="activityUserId">The user that this activity was about. Like the user who filled out the online form</param>
        /// <param name="activityType">Free text activity type string, e.g. "Online Visit", "Email To". Use ActivityLogModel.ActivityTypeNames constants.</param>
        public static int addActivityCompleted(CoreController core, string subject, string activityDetails, int activityUserId, string activityType) {
            try {
                ActivityLogModel log = DbBaseModel.addDefault<ActivityLogModel>(core.cpParent);
                log.name = (subject == null) ? "" : subject;
                log.dateCanceled = null;
                log.dateCompleted = DateTime.Now;
                log.dateScheduled = DateTime.Now;
                log.duration = 0;
                log.link = "";
                log.memberId = activityUserId;
                log.message = string.IsNullOrEmpty(activityDetails) ? "" : activityDetails;
                log.activityType = string.IsNullOrEmpty(activityType) ? ActivityLogModel.ActivityTypeNames.OnlineVisit : activityType;
#pragma warning disable CS0612 // Type or member is obsolete
                log.typeId = 0;
#pragma warning restore CS0612
                log.scheduledStaffId = 0;
                log.visitId = (core?.session?.visit == null) ? 0 : core.session.visit.id;
                log.visitorId = (core?.session?.visitor == null) ? 0 : core.session.visitor.id;
                log.save(core.cpParent);
                return log.id;
            } catch (Exception ex) {
                log(core, $"exception [{ex}]", BaseClasses.CPLogBaseClass.LogLevel.Error);
                return 0;
            }
        }
        //
        //=====================================================================================================
        /// <summary>
        /// add activity about a user to the site's activity log.
        /// This overload accepts a legacy int typeId and converts it to the string activityType.
        /// </summary>
        [Obsolete("Use overload with string activityType instead.", false)]
        public static int addActivityCompleted(CoreController core, string subject, string activityDetails, int activityUserId, int typeId) {
            return addActivityCompleted(core, subject, activityDetails, activityUserId, activityTypeFromId(typeId));
        }
        //
        //=====================================================================================================
        /// <summary>
        /// add activity about a user to the site's activity log for content managers to review
        /// </summary>
        public static int addActivityCompletedVisit(CoreController core, string subject, string activityDetails) {
            core.session.verifyUser();
            return addActivityCompletedVisit(core, subject, activityDetails, core.session.user.id);
        }
        //
        //=====================================================================================================
        /// <summary>
        /// Convert a legacy integer typeId to its string activityType name
        /// </summary>
        private static string activityTypeFromId(int typeId) {
            return typeId switch {
                1 => ActivityLogModel.ActivityTypeNames.OnlineVisit,
                2 => ActivityLogModel.ActivityTypeNames.OnlinePurchase,
                3 => ActivityLogModel.ActivityTypeNames.EmailTo,
                4 => ActivityLogModel.ActivityTypeNames.EmailFrom,
                5 => ActivityLogModel.ActivityTypeNames.CallTo,
                6 => ActivityLogModel.ActivityTypeNames.CallFrom,
                7 => ActivityLogModel.ActivityTypeNames.TextTo,
                8 => ActivityLogModel.ActivityTypeNames.TextFrom,
                9 => ActivityLogModel.ActivityTypeNames.MeetingOnline,
                10 => ActivityLogModel.ActivityTypeNames.MeetingInPerson,
                11 => ActivityLogModel.ActivityTypeNames.ContactUpdate,
                12 => ActivityLogModel.ActivityTypeNames.TextDelivered,
                13 => ActivityLogModel.ActivityTypeNames.TextFailed,
                14 => ActivityLogModel.ActivityTypeNames.TextLinkClicked,
                15 => ActivityLogModel.ActivityTypeNames.TextOptOut,
                16 => ActivityLogModel.ActivityTypeNames.OnlineFormSubmit,
                _ => ActivityLogModel.ActivityTypeNames.OnlineVisit,
            };
        }
        //
        //================================================================================================
        /// <summary>
        /// Add a site Warning: for content managers to make content changes with the site
        ///   Report Warning
        ///       A warning is logged in the site warnings log
        ///           name - a generic description of the warning
        ///               "bad link found on page"
        ///           description - a specific description
        ///               "link to http://www.this.com/pagename was found on http://www.this.com/About-us"
        /// </summary>
        /// <param name="core"></param>
        /// <param name="name">A generic description of the warning that describes the problem, but if the issue occurs again the name will match, like Page Not Found on /Home</param>
        /// <param name="description">Any detail the use will need to debug the problem.</param>
        //
        public static void setSiteWarning(CoreController core, string name, string description, bool addRemove) {
            if (!addRemove) {
                //
                // -- delete the warning
                string sqlDelete = "delete from ccSiteWarnings"
                    + " where (name=" + DbController.encodeSQLText(name) + ")"
                    + " and(description=" + DbController.encodeSQLText(description) + ")"
                    + "";
                core.db.executeNonQuery(sqlDelete);
                return;
            }
            string sql = "select top 1 ID from ccSiteWarnings"
                + " where (name=" + DbController.encodeSQLText(name) + ")"
                + " and(description=" + DbController.encodeSQLText(description) + ")"
                + "";
            using (DataTable dt = core.db.executeQuery(sql)) {
                if (dt.Rows.Count > 0) {
                    //
                    // -- increment count for matching warning
                    int warningId = GenericController.getInteger(dt.Rows[0]["id"]);
                    sql = "update ccsitewarnings "
                        + " set count=count+1,"
                        + " dateLastReported=" + DbController.encodeSQLDate(core.dateTimeNowMockable) + " "
                        + " where id=" + warningId;
                    core.db.executeNonQuery(sql);
                    return;
                }
            }
            //
            // -- insert new record
            using var csData = new CsModel(core);
            if (csData.insert("Site Warnings")) {
                csData.set("name", name);
                csData.set("description", description);
                csData.set("count", 1);
                csData.set("DateLastReported", core.dateTimeNowMockable);
            }
        }
        //
        //================================================================================================
        /// <summary>
        /// log the status of the memory usage of the task scheduler process when it exits. This is useful for debugging memory leaks or performance issues.
        /// </summary>
        /// <param name="core"></param>
        public static void LogMemoryUsage(CoreController core) {
            try {
                var currentProcess = System.Diagnostics.Process.GetCurrentProcess();
                long workingSetMemory = currentProcess.WorkingSet64;
                long virtualMemory = currentProcess.VirtualMemorySize64;
                long privateMemory = currentProcess.PrivateMemorySize64;
                //
                string logMessage = $"TaskScheduler exit, workingSetMemory [{workingSetMemory}], virtualMemory [{virtualMemory}], privateMemory [{privateMemory}]";
                LogController.log(core, logMessage, BaseClasses.CPLogBaseClass.LogLevel.Info);
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage},LogMemoryUsage, exception: {ex.Message}");
            }
        }

    }
}