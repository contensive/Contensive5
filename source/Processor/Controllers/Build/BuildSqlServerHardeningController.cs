
using System;

namespace Contensive.Processor.Controllers.Build {
    //
    //====================================================================================================
    /// <summary>
    /// SQL Server hardening applied during upgrade.
    /// Disables xp_cmdshell, revokes its public execute permission,
    /// and installs a server-level DDL trigger that blocks re-enabling it.
    /// All steps are best-effort: if the service account lacks sysadmin/CONTROL SERVER
    /// the failure is logged and the upgrade continues.
    /// </summary>
    public static class BuildSqlServerHardeningController {
        //
        //====================================================================================================
        /// <summary>
        /// Run all SQL Server hardening steps. Each step is independent and
        /// logged individually so a partial failure does not block the upgrade.
        /// </summary>
        public static void harden(CoreController core, string logPrefix) {
            disableXpCmdShell(core, logPrefix);
            revokeXpCmdShellPublic(core, logPrefix);
            createXpCmdShellBlockTrigger(core, logPrefix);
        }
        //
        //====================================================================================================
        /// <summary>
        /// Disable xp_cmdshell via sp_configure.
        /// Requires sysadmin role.
        /// </summary>
        private static void disableXpCmdShell(CoreController core, string logPrefix) {
            try {
                logger.Info($"{core.logCommonMessage},{logPrefix}, disabling xp_cmdshell");
                core.dbServer.executeNonQuery("EXEC sp_configure 'show advanced options', 1; RECONFIGURE;");
                core.dbServer.executeNonQuery("EXEC sp_configure 'xp_cmdshell', 0; RECONFIGURE;");
                core.dbServer.executeNonQuery("EXEC sp_configure 'show advanced options', 0; RECONFIGURE;");
                logger.Info($"{core.logCommonMessage},{logPrefix}, xp_cmdshell disabled");
            } catch (Exception ex) {
                logger.Warn($"{core.logCommonMessage},{logPrefix}, could not disable xp_cmdshell (may require sysadmin): {ex.Message}");
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Revoke EXECUTE on xp_cmdshell from public.
        /// Requires master database context — the server connection targets master by default.
        /// </summary>
        private static void revokeXpCmdShellPublic(CoreController core, string logPrefix) {
            try {
                logger.Info($"{core.logCommonMessage},{logPrefix}, revoking xp_cmdshell execute from public");
                core.dbServer.executeNonQuery("USE master; REVOKE EXECUTE ON xp_cmdshell TO [public];");
                logger.Info($"{core.logCommonMessage},{logPrefix}, xp_cmdshell execute revoked from public");
            } catch (Exception ex) {
                logger.Warn($"{core.logCommonMessage},{logPrefix}, could not revoke xp_cmdshell from public (may require sysadmin): {ex.Message}");
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Create a server-level DDL trigger that prevents anyone from re-enabling xp_cmdshell
        /// via sp_configure. The trigger fires on ALTER_INSTANCE events and rolls back
        /// any command whose text contains 'xp_cmdshell'.
        /// If the trigger already exists it is replaced (DROP + CREATE).
        /// </summary>
        private static void createXpCmdShellBlockTrigger(CoreController core, string logPrefix) {
            try {
                logger.Info($"{core.logCommonMessage},{logPrefix}, creating server trigger to block xp_cmdshell re-enable");
                //
                // -- drop existing trigger if present (safe to fail silently)
                try {
                    core.dbServer.executeNonQuery(
                        "IF EXISTS (SELECT * FROM sys.server_triggers WHERE name = 'trg_block_xp_cmdshell') "
                        + "DROP TRIGGER trg_block_xp_cmdshell ON ALL SERVER;"
                    );
                } catch {
                    // ignore — trigger may not exist or insufficient permissions
                }
                //
                // -- create the trigger
                core.dbServer.executeNonQuery(@"
CREATE TRIGGER trg_block_xp_cmdshell
ON ALL SERVER
FOR ALTER_INSTANCE
AS
BEGIN
    DECLARE @EventData XML = EVENTDATA();
    IF @EventData.value('(/EVENT_INSTANCE/TSQLCommand/CommandText)[1]', 'NVARCHAR(MAX)') LIKE '%xp_cmdshell%'
    BEGIN
        RAISERROR('Enabling xp_cmdshell is blocked by server policy.', 16, 1);
        ROLLBACK;
    END
END;
");
                logger.Info($"{core.logCommonMessage},{logPrefix}, server trigger trg_block_xp_cmdshell created");
            } catch (Exception ex) {
                logger.Warn($"{core.logCommonMessage},{logPrefix}, could not create xp_cmdshell block trigger (may require CONTROL SERVER): {ex.Message}");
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
