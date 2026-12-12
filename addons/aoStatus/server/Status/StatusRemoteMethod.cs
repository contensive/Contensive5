
using Contensive.BaseClasses;
using Contensive.BaseModels;
using Contensive.Models.Db;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Text;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
//
namespace Contensive.Addons.Status {
    /// <summary>
    /// Run system diagnostics, including both the internal diagnostic class, and every addon with diagnostic set.
    /// If every method returns the first two characters "OK", then the first two characters are OK,
    /// else the failing test is output and the status message should not include the characters (without "OK")
    /// </summary>
    public class StatusRemoteMethod : AddonBaseClass {
        //
        //====================================================================================================
        /// <summary>
        /// Returns OK on success
        /// + available drive space
        /// + log size
        /// </summary>
        public override object Execute(CPBaseClass cp) {
            int hint = 0;
            try {
                var resultList = new StringBuilder();
                var warningsList = new List<string>();
                var genericWarningsList = new List<string>();
                bool showDetail = cp.Site.GetBoolean("Status Endpoint Detail", true) && cp.User.IsAdmin;
                hint = 10;
                if (cp.Site.GetDate("Diagnostics pause until date") > DateTime.Now) {
                    string pausedMessage = showDetail
                        ? $"ok, diagnostics paused until {cp.Site.GetDate("Diagnostics pause until date")}.{Environment.NewLine}{resultList}"
                        : "ok, diagnostics paused.";
                    return BuildResponse(cp, "ok", pausedMessage, showDetail);
                }
                hint = 15;
                //
                // -- on non-production servers, skip all tests except performance and security
                //
                if (!cp.ServerConfig.productionEnvironment) {
                    resultList.AppendLine("ok, non-production environment, operational tests skipped.");
                    string nonProdMessage = showDetail
                        ? $"ok, non-production, operational tests skipped.{Environment.NewLine}{resultList}"
                        : "ok, non-production, operational tests skipped.";
                    return BuildResponse(cp, "ok", nonProdMessage, showDetail, null, warningsList, genericWarningsList);
                }
                hint = 20;
                //
                // -- run built-in site diagnostics (database, task service, email, metadata, etc.)
                //
                string siteDiagError = "";
                if (!RunSiteDiagnostics(cp, resultList, warningsList, genericWarningsList, ref siteDiagError)) {
                    string errorMsg = showDetail ? siteDiagError : "ERROR, a diagnostic check failed.";
                    return BuildResponse(cp, "error", errorMsg, showDetail);
                }
                hint = 30;
                //
                // -- run any collection-registered diagnostic addons
                //
                foreach (var addon in DbBaseModel.createList<AddonModel>(cp, "(diagnostic>0)")) {
                    hint = 40;
                    string testResult = cp.Addon.Execute(addon.ccguid);
                    if (testResult.Length < 2) {
                        string errorMsg = showDetail
                            ? $"ERROR, diagnostic [{addon.name}] failed, it returned an invalid result."
                            : "ERROR, a diagnostic check failed.";
                        return BuildResponse(cp, "error", errorMsg, showDetail);
                    }
                    if (!testResult.Substring(0, 2).Equals("ok", StringComparison.OrdinalIgnoreCase)) {
                        string errorMsg = showDetail
                            ? $"ERROR, diagnostic [{addon.name}] failed, it returned [{testResult}]"
                            : "ERROR, a diagnostic check failed.";
                        return BuildResponse(cp, "error", errorMsg, showDetail);
                    }
                    resultList.AppendLine($"{testResult}, {addon.name}");
                }
                hint = 50;
                //
                // -- include the server diagnostic summary,
                // which is collected by cc.exe --serverdiagnostic and stored in the site property "ServerDiagnosticsStatus".
                // This includes drive space, log file size, domain bindings, alarms, TLS, and windows update status.
                //
                string diagnosticDetail = "";
                if (!GetServerDiagnosticsSummary(cp, ref diagnosticDetail)) {
                    string errorMsg = showDetail
                        ? $"ERROR, {diagnosticDetail}."
                        : "ERROR, server diagnostics failed.";
                    return BuildResponse(cp, "error", errorMsg, showDetail);
                }
                hint = 60;
                //
                // -- backup/reliability check. A missing or failed backup is a monitor error.
                //
                var reliability = ReliabilityDiagnosticsController.GetReliabilityInfo(cp);
                if (reliability == null) {
                    string errorMsg = showDetail
                        ? "ERROR, backup check failed, reliability diagnostics returned null."
                        : "ERROR, backup check failed.";
                    return BuildResponse(cp, "error", errorMsg, showDetail);
                }
                if (!string.IsNullOrEmpty(reliability.backupCheckError)) {
                    string errorMsg = showDetail
                        ? $"ERROR, backup check failed: {reliability.backupCheckError}"
                        : "ERROR, backup check failed.";
                    return BuildResponse(cp, "error", errorMsg, showDetail);
                }
                if (!reliability.lastBackupDate.HasValue) {
                    string errorMsg = showDetail
                        ? "ERROR, backup check failed: no backup found."
                        : "ERROR, backup check failed.";
                    return BuildResponse(cp, "error", errorMsg, showDetail);
                }
                hint = 70;
                string successMessage = showDetail
                    ? $"ok, all tests passed.{Environment.NewLine}{resultList}{diagnosticDetail}"
                    : "ok, all tests passed.";
                return BuildResponse(cp, "ok", successMessage, showDetail, reliability, warningsList, genericWarningsList);
            } catch (Exception ex) {
                cp.Site.ErrorReport(ex, $"Diagnostics hint: {hint}");
                return "ERROR, unexpected exception during diagnostics.";
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Run built-in site-level diagnostic checks: database connectivity, task scheduler,
        /// task runner, email process, SMS provider, root user password, metadata integrity,
        /// and site warnings. Appends ok lines to resultList. Returns false and sets errorMessage
        /// on the first failure.
        /// </summary>
        private static bool RunSiteDiagnostics(CPBaseClass cp, StringBuilder resultList, List<string> warningsList, List<string> genericWarningsList, ref string errorMessage) {
            try {
                //
                // -- test default database connection
                try {
                    using (DataTable dt = cp.Db.ExecuteQuery("select 1 as test")) {
                        if (dt == null || dt.Rows.Count == 0) {
                            errorMessage = "ERROR, database connection test failed (no result returned).";
                            return false;
                        }
                    }
                } catch (Exception exDb) {
                    errorMessage = $"ERROR, database connection test failed: [{exDb.Message}].";
                    return false;
                }
                resultList.AppendLine("ok, database connection passed.");
                //
                // -- test for task scheduler not running (process addons not executed for over 1 hour)
                string oneHourAgo = cp.Db.EncodeSQLDate(DateTime.Now.AddHours(-1));
                if (DbBaseModel.createList<AddonModel>(cp, $"(ProcessNextRun<{oneHourAgo})").Count > 0) {
                    errorMessage = "ERROR, there are process addons unexecuted for over 1 hour. TaskScheduler may not be enabled, or no server is running the Contensive Task Service.";
                    return false;
                }
                //
                // -- test for stuck tasks (started over 1 hour ago, never completed)
                if (DbBaseModel.createList<TaskModel>(cp, $"(dateCompleted is null)and(dateStarted<{oneHourAgo})").Count > 0) {
                    errorMessage = "ERROR, there are tasks that have been executing for over 1 hour. The Task Runner Server may have stopped.";
                    return false;
                }
                resultList.AppendLine("ok, task scheduler running.");
                //
                // -- test for task runner not running (over 100 tasks queued, never started)
                if (DbBaseModel.createList<TaskModel>(cp, "(dateCompleted is null)and(dateStarted is null)").Count > 100) {
                    errorMessage = "ERROR, there are over 100 tasks waiting to be executed. The Task Runner Server may have stopped.";
                    return false;
                }
                resultList.AppendLine("ok, task runner running.");
                //
                // -- verify the email process is running
                if (cp.Site.GetDate("EmailServiceLastCheck") < DateTime.Now.AddHours(-1)) {
                    errorMessage = "ERROR, email process has not executed for over 1 hour.";
                    return false;
                }
                resultList.AppendLine("ok, email process running.");
                //
                // -- verify SMS provider is configured (1=Twilio, 2=AWS)
                int smsProviderId = cp.Site.GetInteger("SMS Provider Id", 2);
                if (smsProviderId == 0) {
                    errorMessage = "ERROR, SMS provider is not configured. Set 'SMS Provider Id' in site settings (1=Twilio, 2=AWS).";
                    return false;
                }
                resultList.AppendLine("ok, SMS provider configured.");
                //
                // -- verify the default root user does not have the well-known default password
                if (DbBaseModel.createList<PersonModel>(cp, "((username='root')and(password='contensive')and(active>0))").Count > 0) {
                    errorMessage = "ERROR, active root user found with default password. Change the root user password or deactivate the account.";
                    return false;
                }
                resultList.AppendLine("ok, root user password check passed.");
                //
                // -- verify the favicon has been customized (not the default install favicon)
                {
                    string faviconFilename = cp.Site.GetText("FaviconFilename", "");
                    if (string.IsNullOrEmpty(faviconFilename)) {
                        errorMessage = "ERROR, no favicon is configured. Upload a custom favicon in Website Settings.";
                        return false;
                    }
                    if (!cp.Site.Name.Equals("kmaintranet", StringComparison.OrdinalIgnoreCase)) {
                        try {
                            byte[] faviconBytes = cp.CdnFiles.ReadBinary(faviconFilename);
                            if (faviconBytes != null && faviconBytes.Length > 0) {
                                using (var md5 = MD5.Create()) {
                                    byte[] hash = md5.ComputeHash(faviconBytes);
                                    string hashHex = BitConverter.ToString(hash).Replace("-", "");
                                    if (hashHex.Equals("560618EBBAA396BB9ECAB303D25B538B", StringComparison.OrdinalIgnoreCase)) {
                                        errorMessage = "ERROR, the favicon is still the default install icon. Upload a custom favicon in Website Settings.";
                                        return false;
                                    }
                                }
                            }
                        } catch (Exception) {
                            // -- if we cannot read the file, skip this check
                        }
                    }
                    resultList.AppendLine("ok, favicon check passed.");
                }
                //
                // -- metadata test: lookup fields without a valid lookup content definition
                using (DataTable dt = cp.Db.ExecuteQuery(
                    "select c.name as contentName, f.name"
                    + " from ccfields f"
                    + " left join ccContent c on c.id = f.LookupContentID"
                    + " where f.Type = 7 and c.id is null and f.LookupContentID > 0 and f.Active > 0 and f.Authorable > 0"
                )) {
                    if (dt.Rows.Count > 0) {
                        string badFieldList = "";
                        foreach (DataRow row in dt.Rows) {
                            badFieldList += $",{row["contentName"]}.{row["name"]}";
                        }
                        errorMessage = $"ERROR, the following field(s) are configured as lookup, but the field's lookup-content is not set [{badFieldList.Substring(1)}].";
                        return false;
                    }
                }
                //
                // -- metadata test: many-to-many fields with incomplete configuration
                using (DataTable dt = cp.Db.ExecuteQuery(
                    "select f.id, f.name as fieldName, pc.name as primaryContentName"
                    + " from ccfields f"
                    + " left join cccontent sc on sc.id = f.ManyToManyContentID"
                    + " left join cccontent pc on pc.id = f.contentid"
                    + " left join cccontent r on r.id = f.ManyToManyRuleContentID"
                    + " left join ccfields rp on (rp.name = f.ManyToManyRulePrimaryField)and(rp.ContentID = r.id)"
                    + " left join ccfields rs on (rs.name = f.ManyToManyRuleSecondaryField)and(rs.ContentID = r.id)"
                    + " where (f.type = 14)and(f.Authorable > 0)and(f.active > 0)"
                    + " and((sc.id is null)or(pc.id is null)or(r.id is null)or(rp.id is null)or(rs.id is null))"
                )) {
                    if (dt.Rows.Count > 0) {
                        string badFieldList = "";
                        foreach (DataRow row in dt.Rows) {
                            badFieldList += $",{row["primaryContentName"]}.{row["fieldName"]}";
                        }
                        errorMessage = $"ERROR, the following field(s) are configured as many-to-many, but the field's many-to-many metadata is not set [{badFieldList.Substring(1)}].";
                        return false;
                    }
                }
                resultList.AppendLine("ok, metadata checks passed.");
                //
                // -- verify no site warnings with alarm set
                if (DbBaseModel.createList<SiteWarningModel>(cp, "((alarm>0)and(active>0))").Count > 0) {
                    int warningCount = DbBaseModel.getCount<SiteWarningModel>(cp, "((alarm>0)and(active>0))");
                    errorMessage = $"ERROR, [{warningCount}] Site Warning(s) with alarm set to true.";
                    return false;
                }
                resultList.AppendLine("ok, no site warning alarms.");
                //
                // -- check for Script Code addons (legacy VBScript/JScript addons are a security risk)
                {
                    int scriptAddonCount = DbBaseModel.getCount<AddonModel>(cp, "((scriptingCode is not null)and(scriptingCode<>'')and(active>0))");
                    if (scriptAddonCount > 0) {
                        string scriptWarning = $"[{scriptAddonCount}] active addon(s) use Script Code, which is a deprecated and unsafe execution method.";
                        resultList.AppendLine($"warning, {scriptWarning}");
                        warningsList.Add(scriptWarning);
                        genericWarningsList.Add("Deprecated addon scripting detected.");
                    } else {
                        resultList.AppendLine("ok, no script code addons.");
                    }
                }
                //
                // -- check that "Deprecate Active Scripting" is enabled (warning only, does not fail status)
                {
                    if (!cp.Site.GetBoolean("deprecate active scripting", true)) {
                        string warning = "Site property 'Deprecate Active Scripting' is false. It should be set to true to block legacy VBScript/JScript addon execution.";
                        resultList.AppendLine($"warning, {warning}");
                        warningsList.Add(warning);
                        genericWarningsList.Add("A recommended security setting is not enabled.");
                    } else {
                        resultList.AppendLine("ok, Deprecate Active Scripting is enabled.");
                    }
                }
                //
                // -- check that "Mustache with Stubble" is enabled (warning only, does not fail status)
                {
                    if (!cp.Site.GetBoolean("mustache with stubble", true)) {
                        string warning = "Site property 'Mustache with Stubble, not Nustache' is false. It should be set to true to use the modern Stubble renderer.";
                        resultList.AppendLine($"warning, {warning}");
                        warningsList.Add(warning);
                        genericWarningsList.Add("A recommended configuration setting is not enabled.");
                    } else {
                        resultList.AppendLine("ok, Mustache with Stubble is enabled.");
                    }
                }
                //
                // -- check robots.txt blocks method= URLs (warning only, does not fail status)
                // -- check both site property and addon-contributed rules (same as actual robots.txt endpoint)
                {
                    string robotsTxt = cp.Site.GetText("robotsTxt");
                    // Add addon-contributed robots.txt rules (all addons, not just active - matches cache behavior)
                    foreach (var addon in DbBaseModel.createList<AddonModel>(cp, "")) {
                        if (!string.IsNullOrWhiteSpace(addon.robotsTxt)) {
                            robotsTxt += Environment.NewLine + addon.robotsTxt;
                        }
                    }
                    bool blocksMethod = false;
                    if (!string.IsNullOrEmpty(robotsTxt)) {
                        foreach (string line in robotsTxt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
                            string trimmed = line.Trim();
                            if (trimmed.StartsWith("Disallow:", StringComparison.OrdinalIgnoreCase) && trimmed.IndexOf("method=", StringComparison.OrdinalIgnoreCase) >= 0) {
                                blocksMethod = true;
                                break;
                            }
                        }
                    }
                    if (!blocksMethod) {
                        string robotsWarning = "robots.txt does not contain a Disallow rule for method= URLs. Add 'Disallow: /*?*method=' to prevent bots from indexing authentication pages.";
                        resultList.AppendLine($"warning, {robotsWarning}");
                        warningsList.Add(robotsWarning);
                        genericWarningsList.Add("Search engine configuration could be improved.");
                    } else {
                        resultList.AppendLine("ok, robots.txt blocks method= URLs.");
                    }
                }
                //
                // -- check for pages used as landing page by multiple normal domains (configuration error, warning only)
                // -- only check normal domains (typeId 0 or 1), exclude forwarding domains (typeId 2 or 3)
                {
                    using (DataTable dt = cp.Db.ExecuteQuery(
                        "select rootPageId, count(*) as domainCount " +
                        "from ccdomains " +
                        "where (rootPageId > 0) and (active > 0) and ((typeId is null) or (typeId <= 1)) " +
                        "group by rootPageId " +
                        "having count(*) > 1"
                    )) {
                        if (dt != null && dt.Rows.Count > 0) {
                            foreach (DataRow row in dt.Rows) {
                                int pageId = Convert.ToInt32(row["rootPageId"]);
                                int domainCount = Convert.ToInt32(row["domainCount"]);
                                string pageWarning = $"Page ID {pageId} is configured as the landing page for {domainCount} different normal domains. This creates canonical URL conflicts. Each domain should have a unique landing page.";
                                resultList.AppendLine($"warning, {pageWarning}");
                                warningsList.Add(pageWarning);
                                genericWarningsList.Add("A domain configuration issue was detected.");
                            }
                        } else {
                            resultList.AppendLine("ok, no duplicate landing pages across normal domains.");
                        }
                    }
                }
                //
                return true;
            } catch (Exception ex) {
                cp.Site.ErrorReport(ex, "Exception in RunSiteDiagnostics");
                errorMessage = $"ERROR, unexpected exception during site diagnostics: [{ex.Message}].";
                return false;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Read the ServerDiagnosticsStatus site property and return a summary of all failed checks.
        /// Returns empty string if there are no fails
        /// </summary>
        private static bool GetServerDiagnosticsSummary(CPBaseClass cp, ref string diagnosticDetail) {
            try {
                string json = cp.Site.GetText("ServerDiagnosticsStatus");
                if (string.IsNullOrEmpty(json)) {
                    diagnosticDetail = "ERROR: Server diagnostic status is unavailable. Verify the server task scheduler is running [cc.exe --serverDiagnostics] as administrator every hour.";
                    return false;
                }
                var status = JsonConvert.DeserializeObject<ServerDiagnosticsStatusModel>(json);
                if (status == null) {
                    diagnosticDetail = "ERROR: Server diagnostic status is not valid (deserialization returned null).";
                    return false;
                }
                if (status.driveSpaceValid) {
                    diagnosticDetail += $"{Environment.NewLine}ok, drive space check passed.";
                } else {
                    diagnosticDetail += $"{Environment.NewLine}{status.driveSpaceErrorMessage}";
                    return false;
                }
                if (status.logFilesValid) {
                    diagnosticDetail += $"{Environment.NewLine}ok, log file check passed.";
                } else {
                    diagnosticDetail += $"{Environment.NewLine}{status.logFilesErrorMessage}";
                    return false;
                }
                if (status.alarmsValid) {
                    diagnosticDetail += $"{Environment.NewLine}ok, alarms check passed.";
                } else {
                    diagnosticDetail += $"{Environment.NewLine}{status.alarmsErrorMessage}";
                    return false;
                }
                if (status.domainBindingsValid) {
                    diagnosticDetail += $"{Environment.NewLine}ok, bindings check passed.";
                } else {
                    diagnosticDetail += $"{Environment.NewLine}{status.domainBindingsErrorMessage}";
                    return false;
                }
                if (!status.windowsUpdateCheckSuccessful) {
                    diagnosticDetail += $"{Environment.NewLine}warning, Windows update check failed: {status.windowsUpdateErrorMessage}";
                } else if (status.windowsUpdateCount > 0) {
                    diagnosticDetail += $"{Environment.NewLine}warning, {status.windowsUpdateCount} Windows update(s) pending (last checked: {status.lastCheckDate:yyyy-MM-dd HH:mm})";
                } else {
                    diagnosticDetail += $"{Environment.NewLine}ok, no Windows updates pending (last checked: {status.lastCheckDate:yyyy-MM-dd HH:mm})";
                }
                if (status.tlsValid) {
                    diagnosticDetail += $"{Environment.NewLine}ok, TLS check passed.";
                } else {
                    diagnosticDetail += $"{Environment.NewLine}{(string.IsNullOrEmpty(status.tlsErrorMessage) ? "ERROR, TLS check failed." : status.tlsErrorMessage)}";
                    return false;
                }
                return true;
            } catch (Exception ex) {
                cp.Site.ErrorReport(ex, "GetServerDiagnosticsSummary");
                diagnosticDetail += $"{Environment.NewLine}ERROR: Exception while reading server diagnostics status.";
                return false;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Return plain text or JSON depending on the format query parameter
        /// </summary>
        private static string BuildResponse(CPBaseClass cp, string status, string message, bool showDetail, StatusResponseModel.StatusReliabilityModel reliabilityOverride = null, List<string> warnings = null, List<string> genericWarnings = null) {
            string version = cp.Version;
            string format = cp.Doc.GetText("format");
            if (!format.Equals("json", StringComparison.OrdinalIgnoreCase)) {
                cp.Response.SetType("text/plain");
                string textResult = $"{message}{Environment.NewLine}contensive v{version}";
                textResult = textResult.ToLower(CultureInfo.InvariantCulture);
                textResult = textResult.Replace("error", "ERROR");
                textResult = Regex.Replace(textResult, @"(\r?\n){2,}", Environment.NewLine);
                return textResult;
            }
            //
            // -- return JSON response with performance metrics
            cp.Response.SetType("application/json");
            StatusResponseModel.StatusMetricsModel metricsModel = null;
            StatusResponseModel.StatusWindowsUpdatesModel windowsUpdates = null;
            StatusResponseModel.StatusSecurityModel security = null;
            StatusResponseModel.StatusPerformanceModel performance = null;
            StatusResponseModel.StatusReliabilityModel reliability = null;
            StatusResponseModel.StatusSeoModel seo = null;
            StatusResponseModel.StatusCrawlHealthModel crawlHealth = null;
            if (showDetail) {
                //
                // -- security/update-hygiene info (Site Monitor roadmap Phase 1). Informational only --
                // does not affect status/statusOk above, which stays reserved for uptime.
                security = SecurityDiagnosticsController.GetSecurityInfo(cp);
                //
                // -- availability/resource-headroom info (Site Monitor roadmap Phase 2). Informational only,
                // same as security above -- does not affect status/statusOk.
                performance = PerformanceDiagnosticsController.GetPerformanceInfo(cp);
                //
                // -- backup/reliability info (Site Monitor roadmap Phase 3, items 2-4).
                // Use the pre-computed result when available to avoid a duplicate API call.
                reliability = reliabilityOverride ?? ReliabilityDiagnosticsController.GetReliabilityInfo(cp);
                //
                // -- read performance metrics from site property (written periodically by the Processor)
                metricsModel = GetMetricsFromSiteProperty(cp);
                //
                // -- include windows update status in JSON response
                try {
                    string serverDiagJson = cp.Site.GetText("ServerDiagnosticsStatus");
                    if (!string.IsNullOrEmpty(serverDiagJson)) {
                        var serverDiag = JsonConvert.DeserializeObject<ServerDiagnosticsStatusModel>(serverDiagJson);
                        if (serverDiag != null) {
                            bool checkSuccessful = serverDiag.windowsUpdateCheckSuccessful;
                            string errorMessage = serverDiag.windowsUpdateErrorMessage ?? "";
                            //
                            // -- Flag stale data so the consumer knows the result may be outdated.
                            // A dead scheduled task could leave months-old data with no indication.
                            TimeSpan timeSinceCheck = DateTime.Now - serverDiag.lastCheckDate;
                            if (timeSinceCheck.TotalDays > 7) {
                                errorMessage = $"Last server diagnostic ran {timeSinceCheck.TotalDays:F0} days ago (last checked {serverDiag.lastCheckDate:yyyy-MM-dd HH:mm}). Results may be outdated.";
                            }
                            windowsUpdates = new StatusResponseModel.StatusWindowsUpdatesModel {
                                updatesAvailable = serverDiag.windowsUpdateCount > 0,
                                updateCount = serverDiag.windowsUpdateCount,
                                updateTitles = serverDiag.windowsUpdateTitles,
                                lastChecked = serverDiag.lastCheckDate,
                                checkSuccessful = checkSuccessful,
                                errorMessage = errorMessage
                            };
                        }
                    }
                } catch (Exception) {
                    // -- if we can't read the server diagnostics, leave windowsUpdates null
                }
                //
                // -- SEO audit summary (Site Monitor roadmap Phase 5a). Written to a site property by
                // -- aoAnalytics after each spider run -- same pattern as PerformanceMetricsStatus above.
                seo = GetSeoFromSiteProperty(cp);
                //
                // -- Crawl health summary. Written to a site property by aoAnalytics after each
                // -- spider run -- same pattern as SeoAuditStatus above.
                crawlHealth = GetCrawlHealthFromSiteProperty(cp);
            }
            var response = new StatusResponseModel {
                version = version,
                status = status,
                message = Regex.Replace(message, @"(\r?\n){2,}", Environment.NewLine).Trim(),
                metrics = metricsModel,
                windowsUpdates = windowsUpdates,
                security = security,
                performance = performance,
                reliability = reliability,
                seo = seo,
                crawlHealth = crawlHealth,
                warnings = showDetail
                    ? ((warnings != null && warnings.Count > 0) ? warnings : null)
                    : ((genericWarnings != null && genericWarnings.Count > 0) ? genericWarnings : null)
            };
            return JsonConvert.SerializeObject(response);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Read the performance metrics from the site property written periodically by the Processor.
        /// Returns null if the property is missing or invalid.
        /// </summary>
        private static StatusResponseModel.StatusMetricsModel GetMetricsFromSiteProperty(CPBaseClass cp) {
            try {
                string json = cp.Site.GetText("PerformanceMetricsStatus");
                if (string.IsNullOrEmpty(json)) { return null; }
                return JsonConvert.DeserializeObject<StatusResponseModel.StatusMetricsModel>(json);
            } catch (Exception) {
                return null;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Read the SEO audit summary from the site property written by aoAnalytics after each spider run.
        /// Returns null if the property is missing or invalid (collection not installed, spider hasn't run).
        /// </summary>
        private static StatusResponseModel.StatusSeoModel GetSeoFromSiteProperty(CPBaseClass cp) {
            try {
                string json = cp.Site.GetText("SeoAuditStatus");
                if (string.IsNullOrEmpty(json)) { return null; }
                return JsonConvert.DeserializeObject<StatusResponseModel.StatusSeoModel>(json);
            } catch (Exception) {
                return null;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Read the crawl health summary from the site property written by aoAnalytics after each spider run.
        /// Returns null if the property is missing or invalid (collection not installed, spider hasn't run).
        /// </summary>
        private static StatusResponseModel.StatusCrawlHealthModel GetCrawlHealthFromSiteProperty(CPBaseClass cp) {
            try {
                string json = cp.Site.GetText("CrawlHealthStatus");
                if (string.IsNullOrEmpty(json)) { return null; }
                return JsonConvert.DeserializeObject<StatusResponseModel.StatusCrawlHealthModel>(json);
            } catch (Exception) {
                return null;
            }
        }
    }
}
