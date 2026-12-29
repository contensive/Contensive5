
using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace Contensive.IisUtil {
    /// <summary>
    /// The IIS configuration of one site, as read by appcmd. Each xml is empty if it could not be read.
    /// </summary>
    internal class SiteAuditInput {
        /// <summary>the application name, also the name of its IIS site and app pool</summary>
        public string siteName { get; set; } = "";
        /// <summary>true for .NET Framework ASPX sites, false for .NET Core WebApi sites</summary>
        public bool isFramework { get; set; }
        /// <summary>the folder the site should run from</summary>
        public string appPath { get; set; } = "";
        /// <summary>the url of the site's files if IIS serves them (like /appName/files/), empty if not (like S3)</summary>
        public string filesUrl { get; set; } = "";
        /// <summary>the folder for filesUrl</summary>
        public string filesPath { get; set; } = "";
        public string appPoolXml { get; set; } = "";
        public string siteXml { get; set; } = "";
        public string preloadXml { get; set; } = "";
        public string dynamicIpXml { get; set; } = "";
        public string directoryBrowseXml { get; set; } = "";
        public string rewriteXml { get; set; } = "";
        public string compilationXml { get; set; } = "";
        public string customErrorsXml { get; set; } = "";
        public string httpErrorsXml { get; set; } = "";
    }
    //
    /// <summary>
    /// Compare the IIS configuration of one site to patterns/iis-configuration.md. Keep the two in step.
    /// Reports only, changes nothing. No IIS access here, so the unit tests can compile this file in as linked source.
    /// </summary>
    internal static class SiteAudit {
        //
        /// <summary>the site does not work, or is likely to fail</summary>
        internal const string errorPrefix = "error|";
        //
        /// <summary>the site works, but a setting is not as expected</summary>
        internal const string warningPrefix = "warning|";
        //
        // ====================================================================================================
        /// <summary>
        /// Return one line per problem, starting with errorPrefix or warningPrefix. Empty if all is correct.
        /// Messages name only this site, because they are shown on this site's status page.
        /// </summary>
        internal static List<string> audit(SiteAuditInput input) {
            var result = new List<string>();
            auditAppPool(input, result);
            auditSite(input, result);
            // nothing else can be read if the site does not exist
            if (find(input.siteXml, "SITE") == null) { return result; }
            auditSecurity(input, result);
            if (input.isFramework) {
                auditRewrite(input, result);
                auditWebConfig(input, result);
            }
            return result;
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Return the app pool the site runs in, or defaultName if the site cannot be read
        /// </summary>
        internal static string getRootAppPool(string siteXml, string defaultName) {
            XElement app = find(siteXml, "SITE")?.Element("site")?.Elements("application").FirstOrDefault(x => attr(x, "path") == "/");
            return defaultTo(attr(app, "applicationPool"), defaultName);
        }
        //
        // ====================================================================================================
        //
        private static void auditAppPool(SiteAuditInput input, List<string> result) {
            XElement poolState = find(input.appPoolXml, "APPPOOL");
            XElement pool = poolState?.Element("add");
            if (pool == null) {
                result.Add($"{errorPrefix}IIS app pool [{getRootAppPool(input.siteXml, input.siteName)}] was not found");
                return;
            }
            expect(result, errorPrefix, "app pool state", attr(poolState, "state"), "Started");
            // .NET Core does not use the CLR version, so a wrong value does not stop the site
            expect(result, input.isFramework ? errorPrefix : warningPrefix, "app pool .NET CLR version", attr(pool, "managedRuntimeVersion"), input.isFramework ? "v4.0" : "");
            expect(result, errorPrefix, "app pool Enable 32-Bit Applications", attr(pool, "enable32BitAppOnWin64"), input.isFramework ? "true" : "false");
            expect(result, errorPrefix, "app pool pipeline mode", attr(pool, "managedPipelineMode"), "Integrated");
            expect(result, warningPrefix, "app pool Start Automatically", attr(pool, "autoStart"), "true");
            XElement process = pool.Element("processModel");
            if (attr(process, "identityType").Equals("LocalSystem", StringComparison.OrdinalIgnoreCase)) {
                result.Add($"{warningPrefix}app pool identity is LocalSystem, which gives the website full control of the server");
            }
            // cc -nf sets these. .NET Core sites do not have them yet
            if (input.isFramework) {
                expect(result, warningPrefix, "app pool start mode", attr(pool, "startMode"), "AlwaysRunning");
                expect(result, warningPrefix, "app pool idle time-out", attr(process, "idleTimeout"), "00:00:00");
            }
        }
        //
        // ====================================================================================================
        //
        private static void auditSite(SiteAuditInput input, List<string> result) {
            XElement siteState = find(input.siteXml, "SITE");
            XElement site = siteState?.Element("site");
            if (site == null) {
                result.Add($"{errorPrefix}IIS site [{input.siteName}] was not found");
                return;
            }
            expect(result, errorPrefix, "site state", attr(siteState, "state"), "Started");
            //
            List<XElement> bindings = site.Element("bindings")?.Elements("binding").ToList() ?? new List<XElement>();
            if (!bindings.Any(x => attr(x, "protocol").Equals("https", StringComparison.OrdinalIgnoreCase))) {
                result.Add($"{warningPrefix}site has no https binding");
            }
            //
            XElement app = site.Elements("application").FirstOrDefault(x => attr(x, "path") == "/");
            if (app == null) {
                result.Add($"{errorPrefix}site has no root application");
                return;
            }
            expect(result, warningPrefix, "site app pool", attr(app, "applicationPool"), input.siteName);
            //
            auditFolder(result, app, "/", input.appPath, "site folder");
            // .NET Core sites serve their files without a virtual directory
            // same path that iisutil verify-cdn-vdir creates, however the url is typed
            string filesUrl = $"/{string.Join("/", input.filesUrl.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))}";
            if (input.isFramework && filesUrl.Length > 1) {
                auditFolder(result, app, filesUrl, input.filesPath, "files virtual directory");
            }
            if (input.isFramework) { auditPreload(input, result, app, bindings); }
        }
        //
        private static void auditFolder(List<string> result, XElement app, string url, string expectedPath, string caption) {
            XElement folder = app.Elements("virtualDirectory").FirstOrDefault(x => attr(x, "path").Equals(url, StringComparison.OrdinalIgnoreCase));
            if (folder == null) {
                result.Add($"{errorPrefix}{caption} [{url}] was not found");
                return;
            }
            string actualPath = Environment.ExpandEnvironmentVariables(attr(folder, "physicalPath"));
            if (expectedPath.Length > 0 && !normalizePath(actualPath).Equals(normalizePath(expectedPath), StringComparison.OrdinalIgnoreCase)) {
                result.Add($"{warningPrefix}{caption} [{url}] is [{actualPath}], expected [{expectedPath}]");
            }
        }
        //
        private static string normalizePath(string path) {
            return path.Replace('/', '\\').TrimEnd('\\');
        }
        //
        // ====================================================================================================
        //
        private static void auditPreload(SiteAuditInput input, List<string> result, XElement app, List<XElement> bindings) {
            expect(result, warningPrefix, "site Preload Enabled", attr(app, "preloadEnabled"), "true");
            XElement section = find(input.preloadXml, "applicationInitialization");
            if (section == null) {
                result.Add($"{warningPrefix}IIS Application Initialization could not be read. Run cc --configure as administrator to install it");
                return;
            }
            expect(result, warningPrefix, "doAppInitAfterRestart", defaultTo(attr(section, "doAppInitAfterRestart"), "false"), "true");
            XElement page = section.Elements("add").FirstOrDefault(x => attr(x, "initializationPage") == "/");
            if (page == null) {
                result.Add($"{warningPrefix}the home page is not set to load at startup (applicationInitialization)");
                return;
            }
            string hostName = attr(page, "hostName");
            // http only, because IIS makes this request over http
            bool hostHasBinding = bindings.Any(x => attr(x, "protocol").Equals("http", StringComparison.OrdinalIgnoreCase)
                && attr(x, "bindingInformation").EndsWith($":{hostName}", StringComparison.OrdinalIgnoreCase));
            if (!hostHasBinding) {
                result.Add($"{warningPrefix}the domain used to load the home page at startup [{hostName}] has no http binding on this site");
            }
        }
        //
        // ====================================================================================================
        //
        private static void auditSecurity(SiteAuditInput input, List<string> result) {
            XElement browse = find(input.directoryBrowseXml, "directoryBrowse");
            if (browse != null && attr(browse, "enabled").Equals("true", StringComparison.OrdinalIgnoreCase)) {
                result.Add($"{warningPrefix}directory browsing is enabled, expected disabled");
            }
            XElement dynamicIp = find(input.dynamicIpXml, "dynamicIpSecurity");
            if (dynamicIp == null) {
                result.Add($"{warningPrefix}Dynamic IP Restrictions could not be read. The Web-IP-Security Windows feature may not be installed");
                return;
            }
            // the limits are tuned per site, so only check that they are on
            if (!isEnabled(dynamicIp.Element("denyByRequestRate"))) { result.Add($"{warningPrefix}Dynamic IP Restrictions, deny by request rate is off"); }
            if (!isEnabled(dynamicIp.Element("denyByConcurrentRequests"))) { result.Add($"{warningPrefix}Dynamic IP Restrictions, deny by concurrent requests is off"); }
            if (attr(dynamicIp, "enableLoggingOnlyMode").Equals("true", StringComparison.OrdinalIgnoreCase)) {
                result.Add($"{warningPrefix}Dynamic IP Restrictions is in logging only mode, so nothing is blocked");
            }
        }
        //
        // ====================================================================================================
        //
        private static void auditRewrite(SiteAuditInput input, List<string> result) {
            XElement rules = find(input.rewriteXml, "rules");
            if (rules == null) {
                result.Add($"{warningPrefix}rewrite rules could not be read. Check WebRewrite.config, and that the IIS URL Rewrite module is installed");
                return;
            }
            if (!isRuleOn(findRule(rules, "BlockPathTraversal"))) {
                result.Add($"{warningPrefix}WebRewrite.config rule [BlockPathTraversal] is missing or off. Copy it from WebRewrite-Sample.config");
            }
            XElement https = findRule(rules, "forward http to https");
            if (!isRuleOn(https)) {
                result.Add($"{warningPrefix}WebRewrite.config rule [forward http to https] is missing or off");
                return;
            }
            bool preloadUsed = find(input.preloadXml, "applicationInitialization")?.Elements("add").Any() ?? false;
            bool skipsPreload = https.Descendants("add").Any(x => attr(x, "pattern").IndexOf("IIS Application Initialization", StringComparison.OrdinalIgnoreCase) >= 0);
            if (preloadUsed && !skipsPreload) {
                result.Add($"{warningPrefix}WebRewrite.config rule [forward http to https] redirects the IIS preload request, so the home page is not loaded at startup. Copy the condition from WebRewrite-Sample.config");
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Settings from the site's Web.config. appcmd leaves out a value that is the IIS default, and these defaults are all correct.
        /// </summary>
        private static void auditWebConfig(SiteAuditInput input, List<string> result) {
            XElement compilation = find(input.compilationXml, "compilation");
            XElement customErrors = find(input.customErrorsXml, "customErrors");
            XElement httpErrors = find(input.httpErrorsXml, "httpErrors");
            if (compilation == null || customErrors == null || httpErrors == null) {
                result.Add($"{warningPrefix}Web.config settings (compilation, customErrors, httpErrors) could not be read");
            }
            if (attr(compilation, "debug").Equals("true", StringComparison.OrdinalIgnoreCase)) {
                result.Add($"{warningPrefix}Web.config compilation debug is [true], expected [false]");
            }
            if (attr(customErrors, "mode").Equals("Off", StringComparison.OrdinalIgnoreCase)) {
                result.Add($"{warningPrefix}Web.config customErrors mode is [Off], so visitors can see error details, expected [RemoteOnly]");
            }
            if (attr(httpErrors, "errorMode").Equals("Detailed", StringComparison.OrdinalIgnoreCase)) {
                result.Add($"{warningPrefix}Web.config httpErrors errorMode is [Detailed], so visitors can see error details, expected [DetailedLocalOnly]");
            }
        }
        //
        private static XElement findRule(XElement rules, string name) {
            return rules.Elements("rule").FirstOrDefault(x => attr(x, "name").Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        //
        private static bool isRuleOn(XElement rule) {
            return rule != null && !attr(rule, "enabled").Equals("false", StringComparison.OrdinalIgnoreCase);
        }
        //
        // ====================================================================================================
        // helpers
        // ====================================================================================================
        //
        private static void expect(List<string> result, string prefix, string caption, string actual, string expected) {
            if (actual.Equals(expected, StringComparison.OrdinalIgnoreCase)) { return; }
            result.Add($"{prefix}{caption} is [{actual}], expected [{expected}]");
        }
        //
        private static bool isEnabled(XElement element) {
            return attr(element, "enabled").Equals("true", StringComparison.OrdinalIgnoreCase);
        }
        //
        private static string defaultTo(string value, string defaultValue) {
            return value.Length == 0 ? defaultValue : value;
        }
        //
        private static string attr(XElement element, string name) {
            return element?.Attribute(name)?.Value ?? "";
        }
        //
        /// <summary>
        /// Return the first element with this name, or null if it is missing or the xml cannot be read.
        /// appcmd names a config section by its full path, so [rules] also finds [system.webServer-rewrite-rules].
        /// </summary>
        private static XElement find(string xml, string elementName) {
            if (string.IsNullOrWhiteSpace(xml)) { return null; }
            try {
                return XElement.Parse(xml.Trim()).DescendantsAndSelf()
                    .FirstOrDefault(x => x.Name.LocalName == elementName || x.Name.LocalName.EndsWith($"-{elementName}", StringComparison.Ordinal));
            } catch (System.Xml.XmlException) {
                return null;
            }
        }
    }
}
