using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Xml;
using System.Xml.Linq;

namespace Contensive.IisUtil {
    /// <summary>
    /// Compares the blocked IP list of an IIS site (ipSecurity) with the requested list, and builds the appcmd.exe arguments to change it.
    /// Each appcmd command saves applicationHost.config, which can restart the site, so nothing is saved if nothing changed, and all changes are saved together.
    /// No IIS access here, so the unit tests can compile this file in as linked source.
    /// </summary>
    internal static class IpBlockSettings {
        //
        /// <summary>
        /// Windows limits a command line to 32767 characters. This leaves room for the path of appcmd.exe.
        /// </summary>
        internal const int maxArgumentsLength = 32000;
        //
        private const string section = "-section:system.webServer/security/ipSecurity";
        //
        /// <summary>
        /// the IIS default, a single address
        /// </summary>
        private const string singleAddressMask = "255.255.255.255";
        //
        // ====================================================================================================
        /// <summary>
        /// Read the list in effect for the site. It includes entries inherited from the server.
        /// </summary>
        internal static string getListSiteArguments(string siteName) {
            return $"list config \"{siteName}\" {section} /xml";
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Read the list set for the whole server.
        /// </summary>
        internal static string getListServerArguments() {
            return $"list config {section} /xml";
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Return the appcmd arguments that make the site deny exactly the requested addresses. Empty if nothing has to change.
        /// More than one command only if the changes do not fit on one command line.
        /// All other entries of the site are removed, including allow entries and entries with a subnet mask.
        /// Entries inherited from the server are kept, because they are set for all sites.
        /// Throws if either xml is not an ipSecurity section, so a failed read is not handled as an empty list.
        /// </summary>
        /// <param name="siteName"></param>
        /// <param name="siteXml">the output of getListSiteArguments</param>
        /// <param name="serverXml">the output of getListServerArguments</param>
        /// <param name="ipAddresses">valid IP addresses to deny</param>
        internal static List<string> getSyncArguments(string siteName, string siteXml, string serverXml, IEnumerable<string> ipAddresses) {
            XElement siteSection = getSection(siteXml);
            List<XElement> entries = siteSection.Elements("add").ToList();
            XElement serverSection = getSection(serverXml);
            var serverEntries = new HashSet<string>(serverSection.Elements("add").Select(x => $"{getKey(x)}|{isAllowed(x)}"));
            List<string> requested = ipAddresses.Select(normalizeRequestedIp).Distinct().ToList();
            //
            var removes = new List<string>();
            var updates = new List<string>();
            var found = new HashSet<string>();
            foreach (XElement entry in entries) {
                string key = getKey(entry);
                if (requested.Contains(key) && found.Add(key)) {
                    if (isAllowed(entry)) { updates.Add($"/\"{getSelector(entry, entries)}.allowed:false\""); }
                } else if (!serverEntries.Contains($"{key}|{isAllowed(entry)}")) {
                    removes.Add($"/-\"{getSelector(entry, entries)}\"");
                }
            }
            var changes = new List<string>();
            // appcmd may leave out a value the site inherits, so use the server value if the site has none
            string allowUnlisted = defaultTo(attr(siteSection, "allowUnlisted"), defaultTo(attr(serverSection, "allowUnlisted"), "true"));
            if (!allowUnlisted.Equals("true", StringComparison.OrdinalIgnoreCase)) {
                changes.Add("/allowUnlisted:true");
            }
            changes.AddRange(removes);
            changes.AddRange(updates);
            changes.AddRange(requested.Where(ip => !found.Contains(ip)).Select(ip => $"/+\"[ipAddress='{ip}',allowed='false']\""));
            return buildCommands(siteName, changes);
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Put the changes in as few commands as possible
        /// </summary>
        private static List<string> buildCommands(string siteName, List<string> changes) {
            string start = $"set config \"{siteName}\" {section}";
            const string commit = " /commit:apphost";
            var result = new List<string>();
            var command = new System.Text.StringBuilder(start);
            foreach (string change in changes) {
                if (command.Length > start.Length && command.Length + 1 + change.Length + commit.Length > maxArgumentsLength) {
                    result.Add($"{command}{commit}");
                    command.Clear().Append(start);
                }
                command.Append(' ').Append(change);
            }
            if (command.Length > start.Length) { result.Add($"{command}{commit}"); }
            return result;
        }
        //
        // ====================================================================================================
        //
        private static XElement getSection(string xml) {
            XElement result = null;
            try {
                result = XElement.Parse((xml ?? "").Trim()).DescendantsAndSelf()
                    .FirstOrDefault(x => x.Name.LocalName == "ipSecurity" || x.Name.LocalName.EndsWith("-ipSecurity", StringComparison.Ordinal));
            } catch (XmlException ex) {
                throw new InvalidOperationException($"The current IP block list could not be read from IIS: {ex.Message}", ex);
            }
            return result ?? throw new InvalidOperationException("The current IP block list could not be read from IIS: no ipSecurity section was returned");
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Identify an entry. For a single address this is the normalized address, so it can be compared with the requested list.
        /// </summary>
        private static string getKey(XElement entry) {
            string ip = normalizeIp(attr(entry, "ipAddress"));
            string mask = normalizeIp(defaultTo(attr(entry, "subnetMask"), singleAddressMask));
            string domainName = attr(entry, "domainName").ToLowerInvariant();
            bool isSingleAddress = mask == singleAddressMask || mask == "ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff";
            return isSingleAddress && domainName.Length == 0 ? ip : $"{ip}/{mask}/{domainName}";
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Select an existing entry, with the values exactly as IIS returned them.
        /// The default subnet mask is not returned. Include it only if needed to tell two entries for the same address apart.
        /// </summary>
        private static string getSelector(XElement entry, List<XElement> entries) {
            string ip = attr(entry, "ipAddress");
            string mask = attr(entry, "subnetMask");
            if (ip.Length > 0 && mask.Length == 0 && entries.Any(x => x != entry && attr(x, "ipAddress") == ip)) { mask = singleAddressMask; }
            var values = new List<string>();
            if (ip.Length > 0) { values.Add($"ipAddress='{ip}'"); }
            if (mask.Length > 0) { values.Add($"subnetMask='{mask}'"); }
            if (attr(entry, "domainName").Length > 0) { values.Add($"domainName='{attr(entry, "domainName")}'"); }
            return $"[{string.Join(",", values)}]";
        }
        //
        private static bool isAllowed(XElement entry) {
            return attr(entry, "allowed").Equals("true", StringComparison.OrdinalIgnoreCase);
        }
        //
        /// <summary>
        /// The same address always returns the same text, like 2001:DB8:0::1 and 2001:db8::1.
        /// The zone of an IPv6 address (%4) is removed, because one value that IIS refuses would stop all changes.
        /// </summary>
        private static string normalizeIp(string ip) {
            if (!IPAddress.TryParse(ip, out IPAddress address)) { return ip; }
            if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6) { address.ScopeId = 0; }
            return address.ToString();
        }
        //
        /// <summary>
        /// Also request ::ffff:1.2.3.4 as 1.2.3.4. Not done for entries read from IIS, so an entry like that is replaced.
        /// </summary>
        private static string normalizeRequestedIp(string ip) {
            return IPAddress.TryParse(ip, out IPAddress address) && address.IsIPv4MappedToIPv6 ? address.MapToIPv4().ToString() : normalizeIp(ip);
        }
        //
        private static string attr(XElement element, string name) {
            return element.Attribute(name)?.Value ?? "";
        }
        //
        private static string defaultTo(string value, string defaultValue) {
            return value.Length > 0 ? value : defaultValue;
        }
    }
}
