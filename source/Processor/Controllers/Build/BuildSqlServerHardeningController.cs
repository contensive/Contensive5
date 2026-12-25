
using System;

namespace Contensive.Processor.Controllers.Build {
    //
    //====================================================================================================
    /// <summary>
    /// SQL Server hardening applied during upgrade.
    /// Checks whether xp_cmdshell is enabled, and if so attempts to disable it,
    /// revoke its public execute permission, and install a server-level DDL trigger
    /// that blocks re-enabling it. If the service account lacks sufficient privileges
    /// the failure is logged with guidance for the administrator to apply the
    /// hardening manually using the scripts saved to privateFiles.
    /// </summary>
    public static class BuildSqlServerHardeningController {
        //
        private const string scriptFolder = "sqlServerHardening";
        //
        //====================================================================================================
        /// <summary>
        /// Run all SQL Server hardening steps:
        /// 1. Detect whether xp_cmdshell is currently enabled.
        /// 2. If already disabled and the block trigger exists, log success and return.
        /// 3. Otherwise attempt to disable, revoke, and install the trigger.
        /// 4. On failure, save the scripts to privateFiles and log admin guidance.
        /// </summary>
        public static void harden(CoreController core, string logPrefix) {
            //
            // -- detect current state
            bool xpCmdShellEnabled;
            try {
                // value_in_use = 1 means xp_cmdshell is enabled
                int configValue = core.dbServer.executeScalar("SELECT CAST(value_in_use AS INT) FROM sys.configurations WHERE name = 'xp_cmdshell'", 0);
                xpCmdShellEnabled = (configValue == 1);
            } catch (Exception ex) {
                logger.Warn($"{core.logCommonMessage},{logPrefix}, could not query xp_cmdshell status (may lack VIEW SERVER STATE): {ex.Message}");
                // cannot even detect state — save scripts and log guidance
                saveScriptsAndLogGuidance(core, logPrefix, "Could not query xp_cmdshell status. The application database account may lack VIEW SERVER STATE permission.");
                return;
            }
            //
            // -- check if the block trigger already exists
            bool triggerExists;
            try {
                int triggerCount = core.dbServer.executeScalar("SELECT COUNT(*) FROM sys.server_triggers WHERE name = 'trg_block_xp_cmdshell'", 0);
                triggerExists = (triggerCount > 0);
            } catch {
                triggerExists = false;
            }
            //
            // -- if already hardened, log and return
            if (!xpCmdShellEnabled && triggerExists) {
                logger.Info($"{core.logCommonMessage},{logPrefix}, xp_cmdshell is disabled and block trigger is in place, no action needed");
                return;
            }
            //
            // -- attempt to apply hardening
            if (xpCmdShellEnabled) {
                logger.Info($"{core.logCommonMessage},{logPrefix}, xp_cmdshell is enabled, attempting to disable");
                if (!tryDisableXpCmdShell(core, logPrefix)) {
                    saveScriptsAndLogGuidance(core, logPrefix, "xp_cmdshell is currently ENABLED but the application account lacks permission to disable it.");
                    return;
                }
                tryRevokeXpCmdShellPublic(core, logPrefix);
            }
            //
            // -- attempt to create the block trigger
            if (!triggerExists) {
                if (!tryCreateBlockTrigger(core, logPrefix)) {
                    saveScriptsAndLogGuidance(core, logPrefix, "xp_cmdshell was disabled but the application account lacks permission to create the server-level block trigger.");
                }
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Attempt to disable xp_cmdshell via sp_configure. Returns true on success.
        /// </summary>
        private static bool tryDisableXpCmdShell(CoreController core, string logPrefix) {
            try {
                core.dbServer.executeNonQuery("EXEC sp_configure 'show advanced options', 1; RECONFIGURE;");
                core.dbServer.executeNonQuery("EXEC sp_configure 'xp_cmdshell', 0; RECONFIGURE;");
                core.dbServer.executeNonQuery("EXEC sp_configure 'show advanced options', 0; RECONFIGURE;");
                logger.Info($"{core.logCommonMessage},{logPrefix}, xp_cmdshell disabled successfully");
                return true;
            } catch (Exception ex) {
                logger.Warn($"{core.logCommonMessage},{logPrefix}, could not disable xp_cmdshell: {ex.Message}");
                return false;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Attempt to revoke EXECUTE on xp_cmdshell from public. Best-effort.
        /// </summary>
        private static void tryRevokeXpCmdShellPublic(CoreController core, string logPrefix) {
            try {
                core.dbServer.executeNonQuery("USE master; REVOKE EXECUTE ON xp_cmdshell TO [public];");
                logger.Info($"{core.logCommonMessage},{logPrefix}, xp_cmdshell execute revoked from public");
            } catch (Exception ex) {
                logger.Warn($"{core.logCommonMessage},{logPrefix}, could not revoke xp_cmdshell from public: {ex.Message}");
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Create a server-level DDL trigger that prevents re-enabling xp_cmdshell.
        /// Returns true on success.
        /// </summary>
        private static bool tryCreateBlockTrigger(CoreController core, string logPrefix) {
            try {
                logger.Info($"{core.logCommonMessage},{logPrefix}, creating server trigger to block xp_cmdshell re-enable");
                //
                // -- drop existing trigger if present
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
                return true;
            } catch (Exception ex) {
                logger.Warn($"{core.logCommonMessage},{logPrefix}, could not create xp_cmdshell block trigger: {ex.Message}");
                return false;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Save the hardening SQL scripts to privateFiles and log an error with
        /// guidance for the administrator to run them manually.
        /// </summary>
        private static void saveScriptsAndLogGuidance(CoreController core, string logPrefix, string reason) {
            try {
                core.privateFiles.saveFile($"{scriptFolder}\\disable-xp-cmdshell.sql", disableXpCmdShellScript);
                core.privateFiles.saveFile($"{scriptFolder}\\create-block-trigger.sql", createBlockTriggerScript);
                core.privateFiles.saveFile($"{scriptFolder}\\verify-hardening.sql", verifyHardeningScript);
            } catch (Exception ex) {
                logger.Warn($"{core.logCommonMessage},{logPrefix}, could not save hardening scripts to privateFiles: {ex.Message}");
            }
            logger.Error(
                $"{core.logCommonMessage},{logPrefix}, SQL Server hardening incomplete. {reason}"
                + " A database administrator should run the hardening scripts saved to the privateFiles/sqlServerHardening folder."
                + " See the 'SQL Server Hardening' help file in the help center for details."
            );
        }
        //
        //====================================================================================================
        // SQL scripts saved to privateFiles for admin use
        //====================================================================================================
        //
        private const string disableXpCmdShellScript = @"-- disable-xp-cmdshell.sql
-- Disables xp_cmdshell and revokes public execute permission.
-- Must be run by a login with sysadmin role.
--
-- Step 1: Disable xp_cmdshell
EXEC sp_configure 'show advanced options', 1;
RECONFIGURE;
EXEC sp_configure 'xp_cmdshell', 0;
RECONFIGURE;
EXEC sp_configure 'show advanced options', 0;
RECONFIGURE;
GO

-- Step 2: Revoke public execute permission
USE master;
REVOKE EXECUTE ON xp_cmdshell TO [public];
GO

-- Step 3: Verify
SELECT name, CAST(value_in_use AS INT) AS [enabled]
FROM sys.configurations
WHERE name = 'xp_cmdshell';
-- expected result: enabled = 0
GO
";
        //
        private const string createBlockTriggerScript = @"-- create-block-trigger.sql
-- Creates a server-level DDL trigger that prevents anyone from
-- re-enabling xp_cmdshell via sp_configure.
-- Must be run by a login with CONTROL SERVER or sysadmin.

-- Drop existing trigger if present
IF EXISTS (SELECT * FROM sys.server_triggers WHERE name = 'trg_block_xp_cmdshell')
    DROP TRIGGER trg_block_xp_cmdshell ON ALL SERVER;
GO

-- Create the trigger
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
GO

-- Verify
SELECT name, is_disabled
FROM sys.server_triggers
WHERE name = 'trg_block_xp_cmdshell';
-- expected result: one row with is_disabled = 0
GO
";
        //
        private const string verifyHardeningScript = @"-- verify-hardening.sql
-- Run this script to check the current hardening state.

-- Check 1: Is xp_cmdshell disabled?
SELECT
    name,
    CAST(value_in_use AS INT) AS [enabled]
FROM sys.configurations
WHERE name = 'xp_cmdshell';
-- expected: enabled = 0

-- Check 2: Is the block trigger in place?
SELECT name, is_disabled
FROM sys.server_triggers
WHERE name = 'trg_block_xp_cmdshell';
-- expected: one row with is_disabled = 0
GO
";
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }
}
