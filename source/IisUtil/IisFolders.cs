
using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace Contensive.IisUtil {
    /// <summary>
    /// Find the folders used by all IIS sites, and the Windows account each one runs as.
    /// No IIS access here, so the unit tests can compile this file in as linked source.
    /// </summary>
    internal static class IisFolders {
        //
        /// <summary>
        /// Return one line per IIS folder, site|account|path. The arguments are the output of appcmd list with /xml, app pools also with /config:*
        /// </summary>
        internal static List<string> list(string virtualDirectoriesXml, string applicationsXml, string appPoolsXml) {
            Dictionary<string, string> accounts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (XElement pool in XElement.Parse(appPoolsXml.Trim()).Elements("APPPOOL")) {
                XElement process = pool.Element("add")?.Element("processModel");
                string name = attr(pool, "APPPOOL.NAME");
                accounts[name] = getAccount(name, attr(process, "identityType"), attr(process, "userName"));
            }
            Dictionary<string, XElement> applications = XElement.Parse(applicationsXml.Trim()).Elements("APP")
                .GroupBy(x => attr(x, "APP.NAME"), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            foreach (XElement folder in XElement.Parse(virtualDirectoriesXml.Trim()).Elements("VDIR")) {
                if (!applications.TryGetValue(attr(folder, "APP.NAME"), out XElement application)) { continue; }
                // -- without an app pool the application cannot run
                if (!accounts.TryGetValue(attr(application, "APPPOOL.NAME"), out string account)) { continue; }
                result.Add($"{attr(application, "SITE.NAME")}|{account}|{Environment.ExpandEnvironmentVariables(attr(folder, "physicalPath"))}");
            }
            return result;
        }
        //
        /// <summary>
        /// Return the Windows account for an app pool identity
        /// </summary>
        internal static string getAccount(string poolName, string identityType, string userName) {
            switch (identityType.ToLowerInvariant()) {
                case "":
                case "applicationpoolidentity":
                    return $@"IIS AppPool\{poolName}";
                case "networkservice":
                    return @"NT AUTHORITY\NETWORK SERVICE";
                case "localservice":
                    return @"NT AUTHORITY\LOCAL SERVICE";
                case "localsystem":
                    return @"NT AUTHORITY\SYSTEM";
                case "specificuser":
                    return userName;
                default:
                    throw new InvalidOperationException($"App pool [{poolName}] has an unknown identity type [{identityType}]");
            }
        }
        //
        private static string attr(XElement element, string name) {
            return element?.Attribute(name)?.Value ?? "";
        }
    }
}
