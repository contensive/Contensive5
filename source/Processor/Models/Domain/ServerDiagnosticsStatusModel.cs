
using System;
using System.Collections.Generic;

namespace Contensive.Processor.Models.Domain {
    /// <summary>
    /// Model for server diagnostics status, serialized to JSON and stored in site property "ServerDiagnosticsStatus".
    /// Written by the CLI serverdiagnostic command, read by the SiteDiagnosticsAddon (/status remote method).
    /// </summary>
    public class ServerDiagnosticsStatusModel {
        public DateTime lastCheckDate { get; set; }
        //
        // -- Windows Update fields
        public int windowsUpdateCount { get; set; }
        public List<string> windowsUpdateTitles { get; set; }
        public bool windowsUpdateCheckSuccessful { get; set; }
        public string windowsUpdateErrorMessage { get; set; }
        //
        // -- Domain Bindings fields
        public bool domainBindingsValid { get; set; }
        public string domainBindingsErrorMessage { get; set; }
        //
        // -- Drive Space fields
        public bool driveSpaceValid { get; set; }
        public string driveSpaceErrorMessage { get; set; }
        //
        // -- Log File fields
        public bool logFilesValid { get; set; }
        public string logFilesErrorMessage { get; set; }
        //
        // -- Alarm fields
        public bool alarmsValid { get; set; }
        public string alarmsErrorMessage { get; set; }
        //
        // -- TLS fields
        public bool tlsValid { get; set; }
        public string tlsErrorMessage { get; set; }
        //
        // -- IIS configuration of this site only, compared to patterns/iis-configuration.md
        // -- valid by default, so a result saved before this check was added is not reported as a failure
        public bool iisValid { get; set; } = true;
        public string iisErrorMessage { get; set; } = "";
        public List<string> iisWarnings { get; set; } = new List<string>();
        //
        // -- Overall status
        public bool allChecksSuccessful { get; set; }
    }
}
