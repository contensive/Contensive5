
using System;

namespace Contensive.Processor.Controllers.Build {
    //
    //====================================================================================================
    /// <summary>
    /// CDN (cdnFiles) hardening applied during upgrade.
    /// Writes a restrictive IIS web.config to the root of the cdnFiles path
    /// that disables all managed handlers and blocks executable file extensions.
    /// The cdnFiles virtual directory should only serve static content.
    /// </summary>
    public static class BuildCdnHardeningController {
        //
        //====================================================================================================
        /// <summary>
        /// Run all CDN hardening steps. Each step is independent and
        /// logged individually so a partial failure does not block the upgrade.
        /// </summary>
        public static void harden(CoreController core, string logPrefix) {
            writeCdnWebConfig(core, logPrefix);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Write a web.config to the root of cdnFiles that restricts IIS to
        /// serving static files only and blocks dangerous file extensions.
        /// Overwrites any existing web.config at that location.
        /// </summary>
        private static void writeCdnWebConfig(CoreController core, string logPrefix) {
            try {
                logger.Info($"{core.logCommonMessage},{logPrefix}, writing cdn web.config to restrict cdnFiles to static content");
                string webConfigContent = @"<configuration>
  <system.webServer>
    <handlers>
      <clear />
      <add name=""StaticFile"" path=""*"" verb=""*""
           modules=""StaticFileModule""
           resourceType=""Either""
           requireAccess=""Read"" />
    </handlers>
    <security>
      <requestFiltering>
        <fileExtensions allowUnlisted=""true"">
          <clear />
          <add fileExtension="".aspx"" allowed=""false"" />
          <add fileExtension="".ashx"" allowed=""false"" />
          <add fileExtension="".asmx"" allowed=""false"" />
          <add fileExtension="".asp"" allowed=""false"" />
          <add fileExtension="".asa"" allowed=""false"" />
          <add fileExtension="".cshtml"" allowed=""false"" />
          <add fileExtension="".vbhtml"" allowed=""false"" />
          <add fileExtension="".svc"" allowed=""false"" />
          <add fileExtension="".rem"" allowed=""false"" />
          <add fileExtension="".soap"" allowed=""false"" />
          <add fileExtension="".config"" allowed=""false"" />
          <add fileExtension="".cs"" allowed=""false"" />
          <add fileExtension="".vb"" allowed=""false"" />
          <add fileExtension="".dll"" allowed=""false"" />
          <add fileExtension="".exe"" allowed=""false"" />
          <add fileExtension="".bat"" allowed=""false"" />
          <add fileExtension="".cmd"" allowed=""false"" />
          <add fileExtension="".ps1"" allowed=""false"" />
          <add fileExtension="".php"" allowed=""false"" />
          <add fileExtension="".jsp"" allowed=""false"" />
          <add fileExtension="".cgi"" allowed=""false"" />
        </fileExtensions>
      </requestFiltering>
    </security>
  </system.webServer>
</configuration>
";
                core.cdnFiles.saveFile("web.config", webConfigContent);
                logger.Info($"{core.logCommonMessage},{logPrefix}, cdn web.config written successfully");
            } catch (Exception ex) {
                logger.Warn($"{core.logCommonMessage},{logPrefix}, could not write cdn web.config: {ex.Message}");
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }
}
