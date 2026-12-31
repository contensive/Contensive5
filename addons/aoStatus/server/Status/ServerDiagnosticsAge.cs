using System;

namespace Contensive.Addons.Status {
    /// <summary>
    /// Detect that the scheduled task running cc --serverdiagnostic has stopped, so an old result is not reported as current.
    /// </summary>
    internal static class ServerDiagnosticsAge {
        /// <summary>
        /// The task runs every 15 minutes. Two hours allows for a reboot or slow runs.
        /// </summary>
        internal static readonly TimeSpan maxAge = TimeSpan.FromHours(2);
        //
        /// <summary>
        /// Return an error message if the last check is too old, else an empty string.
        /// </summary>
        internal static string getError(DateTime lastCheckDate, DateTime now) {
            if (now - lastCheckDate <= maxAge) { return ""; }
            string lastRun = lastCheckDate == DateTime.MinValue ? "never" : $"{lastCheckDate:yyyy-MM-dd HH:mm}";
            return $"ERROR: Server diagnostics are out of date, last run: {lastRun}. Verify the Windows scheduled task [Contensive Server Diagnostics] is enabled and running, and see its log in ProgramData\\Contensive\\Logs\\ServerDiagnostic.log.";
        }
    }
}
