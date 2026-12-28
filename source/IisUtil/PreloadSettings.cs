
using System;

namespace Contensive.IisUtil {
    /// <summary>
    /// Builds the appcmd.exe arguments that keep an IIS site loaded, so visitors do not wait for a cold start.
    /// No IIS access here, so the unit tests can compile this file in as linked source.
    /// </summary>
    internal static class PreloadSettings {
        //
        /// <summary>
        /// the Windows feature (DISM name) that adds the applicationInitialization section to IIS
        /// </summary>
        internal const string windowsFeatureName = "IIS-ApplicationInit";
        //
        /// <summary>
        /// the IIS global module installed by the feature
        /// </summary>
        internal const string globalModuleName = "ApplicationInitializationModule";
        //
        private const string section = "-section:system.webServer/applicationInitialization";
        //
        // ====================================================================================================
        /// <summary>
        /// DISM arguments to install the feature. /all also enables the parent features it needs.
        /// </summary>
        internal static string getInstallFeatureArguments() {
            return $"/online /enable-feature /featurename:{windowsFeatureName} /all /norestart /quiet";
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Start the app pool with IIS and never stop it for being idle.
        /// </summary>
        internal static string getAppPoolArguments(string poolName) {
            return $"set apppool /apppool.name:\"{poolName}\" /startMode:AlwaysRunning /processModel.idleTimeout:00:00:00";
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Load the site's root application as soon as its worker process starts.
        /// </summary>
        internal static string getAppArguments(string siteName) {
            return $"set app /app.name:\"{siteName}/\" /preloadEnabled:true";
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Read the site's applicationInitialization section.
        /// </summary>
        internal static string getListSectionArguments(string siteName) {
            return $"list config \"{siteName}\" {section}";
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Request the home page, using the site's domain, when the application starts and after each recycle.
        /// The page is the unique key of the collection, so an existing entry is updated and not added again.
        /// Saved to applicationHost.config because the site's web.config is replaced on upgrade.
        /// </summary>
        /// <param name="siteName"></param>
        /// <param name="domainName"></param>
        /// <param name="currentSectionXml">the output of getListSectionArguments</param>
        internal static string getSectionArguments(string siteName, string domainName, string currentSectionXml) {
            bool homePageExists = (currentSectionXml ?? "").IndexOf("initializationPage=\"/\"", StringComparison.OrdinalIgnoreCase) >= 0;
            string page = homePageExists
                ? $"/[initializationPage='/'].hostName:\"{domainName}\""
                : $"/+\"[initializationPage='/',hostName='{domainName}']\"";
            return $"set config \"{siteName}\" {section} /doAppInitAfterRestart:true {page} /commit:apphost";
        }
    }
}
