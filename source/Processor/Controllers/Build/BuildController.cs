
using Contensive.BaseClasses;
using Contensive.Models.Db;
using Contensive.Exceptions;
using Contensive.Processor.Models.Domain;
using Contensive.Processor.Properties;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Data;
using System.Linq;
using static Contensive.Processor.Constants;
using static Contensive.Processor.Controllers.GenericController;
using System.Xml;
using System.Xml.Linq;

namespace Contensive.Processor.Controllers.Build {
    //
    //====================================================================================================
    /// <summary>
    /// code to built and upgrade apps
    /// not IDisposable - not contained classes that need to be disposed
    /// </summary>
    public static class BuildController {
        //
        //====================================================================================================
        /// <summary>
        /// Reinstall the core collectin. 
        /// if repair false, only install the base collection without any dependencies
        /// If repair true, include all dependencies from base install, plus reinstall all collections installed
        /// </summary>
        /// <param name="core"></param>
        /// <param name="isNewBuild"></param>
        /// <param name="repair"></param>
        public static List<string> upgrade(CoreController core, bool isNewBuild, bool repair) {
            //
            // -- the website and the other processes are told to clear their cache once, when the outermost install ends
            using IDisposable installScope = core.cache.beginInstall();
            var installationErrors = new List<string>();
            try {
                //
                // -- increase sql timeout for upgrade operations (default is 30s which can timeout on large databases)
                int savedSqlCommandTimeout = core.db.sqlCommandTimeout;
                core.db.sqlCommandTimeout = 300;
                //
                logger.Info($"{core.logCommonMessage},AppBuilderController.upgrade, app [" + core.appConfig.name + "], repair (reinstall base with dependencies, update critical site properties, and reinstall all Library collections) [" + repair + "]");
                string logPrefix = "upgrade[" + core.appConfig.name + "]";
                //
                {
                    //
                    // -- SQL Server hardening: disable xp_cmdshell, revoke public execute, block re-enable.
                    //    Best-effort — failures are logged and do not block the upgrade.
                    logger.Info($"{core.logCommonMessage},{logPrefix}, SQL Server hardening");
                    BuildSqlServerHardeningController.harden(core, logPrefix);
                    //
                    // -- CDN hardening: write restrictive web.config to cdnFiles to block script execution.
                    //    Best-effort — failures are logged and do not block the upgrade.
                    logger.Info($"{core.logCommonMessage},{logPrefix}, CDN hardening");
                    BuildCdnHardeningController.harden(core, logPrefix);
                    //
                    // -- Verify core table fields first, before any reads that depend on system tables.
                    //    This ensures columns exist before dataBuildVersion or domain reads attempt to use them.
                    verifyBasicTables(core, logPrefix);
                    //
                    string DataBuildVersion = core.siteProperties.dataBuildVersion;
                    if (versionIsOlder(DataBuildVersion, "4.1.636")) {
                        // this is a test
                    }
                    //
                    // -- determine primary domain
                    string primaryDomain = core.appConfig.name;
                    if (core.appConfig.domainList.Count > 0) {
                        primaryDomain = core.appConfig.domainList[0];
                    }
                    //
                    // verify current database meets minimum field requirements (before installing base collection)
                    logger.Info($"{core.logCommonMessage},{logPrefix}, verify existing database fields meet requirements");
                    verifySqlfieldCompatibility(core, logPrefix);
                    //
                    // -- verify base collection
                    logger.Info($"{core.logCommonMessage},{logPrefix}, install base collection");
                    var context = new Stack<string>();
                    context.Push("NewAppController.upgrade call installbasecollection, repair [" + repair + "]");
                    var collectionsInstalledList = new List<string>();
                    List<string> nonCriticalErrorList = new List<string>();
                    bool skipCdefInstall = false;
                    CollectionInstallController.installBaseCollection(core, context, isNewBuild, repair, ref nonCriticalErrorList, logPrefix, collectionsInstalledList, skipCdefInstall);
                    foreach (string nonCriticalError in nonCriticalErrorList) {
                        installationErrors.Add(nonCriticalError);
                    }
                    //
                    // -- verify staff group
                    GroupModel StaffGroup = verifyGroup(core, logPrefix, defaultStaffGroupGuid, defaultStaffGroupName);
                    //
                    // -- verify site managers group
                    GroupModel SiteManagerGroup = verifyGroup(core, logPrefix, defaultSiteManagerGuid, defaultSiteManagerName);
                    //
                    // -- verify the cdn virtual directory exists (safe for upgrades, only adds if missing)
                    logger.Info($"{core.logCommonMessage},{logPrefix}, verify cdn virtual directory");
                    core.webServer.verifyCdnVirtualDirectory();
                    //
                    // -- upgrade work only for the first build, not upgrades of version 5+
                    if (isNewBuild) {
                        //
                        // -- verify iis configuration
                        // -- detect framework vs core by checking for default.aspx in the app root
                        string appPath = core.appConfig.effectiveAppPath;
                        bool isFrameworkSite = System.IO.File.Exists(System.IO.Path.Combine(appPath, "default.aspx"));
                        logger.Info($"{core.logCommonMessage},{logPrefix}, verify iis configuration, isFramework [{isFrameworkSite}]");
                        core.webServer.verifySite(core.appConfig.name, primaryDomain, appPath, isFrameworkSite);
                        //
                        // -- verify root developer
                        logger.Info($"{core.logCommonMessage},{logPrefix}, verify developer user");
                        var root = DbBaseModel.create<PersonModel>(core.cpParent, defaultRootUserGuid);
                        if (root == null) {
                            logger.Info($"{core.logCommonMessage},{logPrefix}, root user guid not found, test for root username");
                            var rootList = DbBaseModel.createList<PersonModel>(core.cpParent, "(username='root')");
                            if (rootList.Count > 0) {
                                logger.Info($"{core.logCommonMessage},{logPrefix}, root username found");
                                root = rootList.First();
                            }
                        }
                        if (root == null) {
                            string generatedPassword = GenericController.getRandomString(16);
                            logger.Info($"{core.logCommonMessage},{logPrefix}, root user not found, adding root user with generated password");
                            root = DbBaseModel.addEmpty<PersonModel>(core.cpParent);
                            root.name = defaultRootUserName;
                            root.firstName = defaultRootUserName;
                            root.username = defaultRootUserUsername;
                            root.password = generatedPassword;
                            root.developer = true;
                            root.contentControlId = ContentMetadataModel.getContentId(core, "people");
                            try {
                                root.save(core.cpParent);
                            } catch (Exception ex) {
                                string errMsg = "error prevented root user update";
                                logger.Error(ex, $"{core.logCommonMessage},{errMsg}");
                            }
                        }
                        //
                        // -- verify root user
                        if (root != null && SiteManagerGroup != null) {
                            //
                            // -- verify root is in site managers
                            var memberRuleList = DbBaseModel.createList<MemberRuleModel>(core.cpParent, "(groupid=" + SiteManagerGroup.id + ")and(MemberID=" + root.id + ")");
                            if (memberRuleList.Count() == 0) {
                                var memberRule = DbBaseModel.addEmpty<MemberRuleModel>(core.cpParent);
                                memberRule.groupId = SiteManagerGroup.id;
                                memberRule.memberId = root.id;
                                memberRule.save(core.cpParent);
                            }
                        }
                        //
                        // -- set build version so a scratch build will not go through data conversion
                        DataBuildVersion = CoreController.codeVersion();
                        core.siteProperties.dataBuildVersion = CoreController.codeVersion();
                    }
                    //
                    // -- data updates
                    logger.Info($"{core.logCommonMessage},{logPrefix}, run database migrations, DataBuildVersion [" + DataBuildVersion + "], software version [" + CoreController.codeVersion() + "]");
                    bool dataMigrated = BuildDataMigrationController.migrateData(core, DataBuildVersion, logPrefix, out string migrationError);
                    if (!dataMigrated) { installationErrors.Add(migrationError); }
                    //
                    //
                    // -- populate textLength from current db schema for existing text fields
                    logger.Info($"{core.logCommonMessage},{logPrefix}, verify text field lengths");
                    verifyTextFieldLengths(core, logPrefix);
                    //
                    // -- verify longtext fields are nvarchar(max) in the database
                    logger.Info($"{core.logCommonMessage},{logPrefix}, verify longtext fields are nvarchar(max)");
                    verifyLongTextFieldsAreMax(core, logPrefix);
                    //
                    //  verify data
                    logger.Info($"{core.logCommonMessage},{logPrefix}, verify records required");
                    verifyAdminMenus(core, DataBuildVersion);
                    verifyLanguageRecords(core);
                    verifyCountries(core);
                    verifyStates(core);
                    verifyLibraryFolders(core);
                    verifyLibraryFileTypes(core);
                    verifyDefaultGroups(core);
                    //
                    // -- verify many to many triggers for all many-to-many fields
                    verifyManyManyDeleteTriggers(core);
                    //
                    // -- remove duplicate navigator entries (same name and parentId)
                    logger.Info($"{core.logCommonMessage},{logPrefix}, remove duplicate navigator entries");
                    removeDuplicateNavigatorEntries(core);
                    //
                    logger.Info($"{core.logCommonMessage},{logPrefix}, verify Site Properties");
                    if (repair) {
                        //
                        // -- repair, set values to what the default system uses
                        core.siteProperties.setProperty(sitePropertyName_ServerPageDefault, sitePropertyDefaultValue_ServerPageDefault);
                        core.siteProperties.setProperty("AdminURL", "/" + core.appConfig.adminRoute);
                    }
                    //
                    // todo remove site properties not used, put all in preferences
                    core.siteProperties.getText("AllowAutoLogin", "False");
                    core.siteProperties.getText("AllowChildMenuHeadline", "True");
                    core.siteProperties.getText("AllowContentAutoLoad", "True");
                    core.siteProperties.getText("AllowContentSpider", "False");
                    core.siteProperties.getText("AllowContentWatchLinkUpdate", "True");
                    core.siteProperties.getText("ConvertContentText2HTML", "False");
                    core.siteProperties.getText("AllowMemberJoin", "False");
                    core.siteProperties.getText("AllowPasswordEmail", "True");
                    core.siteProperties.getText("AllowWorkflowAuthoring", "False");
                    core.siteProperties.getText("ArchiveAllowFileClean", "False");
                    core.siteProperties.getText("ArchiveRecordAgeDays", "2");
                    core.siteProperties.getText("ArchiveTimeOfDay", "2:00:00 AM");
                    core.siteProperties.getText("BreadCrumbDelimiter", "&nbsp;&gt;&nbsp;");
                    core.siteProperties.getText("CalendarYearLimit", "1");
                    core.siteProperties.getText("ContentPageCompatibility21", "false");
                    core.siteProperties.getText("DefaultFormInputHTMLHeight", "500");
                    core.siteProperties.getText("DefaultFormInputTextHeight", "1");
                    core.siteProperties.getText("DefaultFormInputWidth", "60");
                    core.siteProperties.getText("EditLockTimeout", "5");
                    core.siteProperties.getText("EmailAdmin", core.cpParent.ServerConfig.defaultEmailContact);
                    core.siteProperties.getText("EmailFromAddress", core.cpParent.ServerConfig.defaultEmailContact);
                    core.siteProperties.getText("EmailPublishSubmitFrom", core.cpParent.ServerConfig.defaultEmailContact);
                    core.siteProperties.getText("Language", "English");
                    core.siteProperties.getText("PageContentMessageFooter", "Copyright " + core.appConfig.domainList[0]);
                    core.siteProperties.getText("SelectFieldLimit", "4000");
                    core.siteProperties.getText("SelectFieldWidthLimit", "100");
                    core.siteProperties.getText("SMTPServer", "127.0.0.1");
                    core.siteProperties.getText("TextSearchEndTag", "<!-- TextSearchEnd -->");
                    core.siteProperties.getText("TextSearchStartTag", "<!-- TextSearchStart -->");
                    core.siteProperties.getBoolean("AllowLinkAlias", true);
                    core.siteProperties.getBoolean("allow plain text password", false);
                    core.siteProperties.getBoolean("ALLOW ADDONLIST EDITOR FOR QUICK EDITOR", true);
                    //
                    AddonModel defaultRouteAddon = core.cacheRuntime.addonCache.create(core.siteProperties.defaultRouteId);
                    if (defaultRouteAddon == null) {
                        defaultRouteAddon = core.cacheRuntime.addonCache.create(addonGuidPageManager);
                        if (defaultRouteAddon != null) {
                            core.siteProperties.defaultRouteId = defaultRouteAddon.id;
                        }
                    }
                    //
                    // - if repair, reinstall all upgradable collections not already re-installed
                    if (repair) {
                        foreach (var collection in DbBaseModel.createList<AddonCollectionModel>(core.cpParent, "(updatable>0)")) {
                            if (!collectionsInstalledList.Contains(collection.ccguid)) {
                                //
                                // -- install all of them, accumulate errors but do not stop
                                ErrorReturnModel installErrorMessage = new();
                                nonCriticalErrorList = new List<string>();
                                CollectionLibraryController.installCollectionFromLibrary(core, false, new Stack<string>(), collection.ccguid, ref installErrorMessage, isNewBuild, repair, ref nonCriticalErrorList, "", ref collectionsInstalledList, skipCdefInstall);
                                foreach (string error in installErrorMessage.errors) {
                                    installationErrors.Add($"Collection [{collection.name}]: {error}");
                                }
                                foreach (string warning in installErrorMessage.warnings) {
                                    installationErrors.Add($"Collection [{collection.name}]: {warning}");
                                }
                                foreach (string nonCriticalError in nonCriticalErrorList) {
                                    installationErrors.Add($"Collection [{collection.name}]: {nonCriticalError}");
                                }
                            }
                        }
                    }
                    //
                    int StyleSN = core.siteProperties.getInteger("StylesheetSerialNumber");
                    if (StyleSN > 0) {
                        StyleSN += 1;
                        core.siteProperties.setProperty("StylesheetSerialNumber", StyleSN.ToString());
                    }
                    //
                    // clear all cache
                    core.cache.invalidateAll();
                    if (isNewBuild) {
                        //
                        // -- setup default site
                        verifyBasicWebSiteData(core);
                    }
                    //
                    // ----- internal upgrade complete. Each data migration step has set its own version. When all of them passed, the database
                    //       matches this code. Reports and the admin site test for that. If a step failed, keep the version of the last one that passed
                    if (dataMigrated) {
                        logger.Info($"{core.logCommonMessage},{logPrefix}, internal upgrade complete, set Buildversion to " + CoreController.codeVersion());
                        core.siteProperties.setProperty("BuildVersion", CoreController.codeVersion());
                    }
                    //
                    // ----- Explain, put up a link and exit without continuing
                    core.cache.invalidateAll();
                    logger.Info($"{core.logCommonMessage},{logPrefix}, Upgrade Complete");
                }
                //
                // -- restore sql timeout
                core.db.sqlCommandTimeout = savedSqlCommandTimeout;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
            return installationErrors;
        }
        //
        //====================================================================================================
        /// <summary>
        /// verify there is only one group with this name and guid. merge dups to the first.
        /// </summary>
        /// <param name="core"></param>
        /// <param name="logPrefix"></param>
        /// <param name="groupGuid"></param>
        /// <param name="groupName"></param>
        /// <returns></returns>
        private static GroupModel verifyGroup(CoreController core, string logPrefix, string groupGuid, string groupName) {
            //
            // -- site managers group is created in the base collection install, with the wrong guid. fix the guid before verifying the group fix new builds.
            core.db.executeNonQuery($"update ccGroups set ccguid={DbController.encodeSQLText(groupGuid)} where name={DbController.encodeSQLText(groupName)};");

            logger.Info($"{core.logCommonMessage},{logPrefix}, verify group [{groupName}]");
            GroupModel group = null;
            List<GroupModel> groups = DbBaseModel.createList<GroupModel>(core.cpParent, $"ccguid={DbController.encodeSQLText(groupGuid)}");
            if (groups.Count == 0) {
                logger.Info($"{core.logCommonMessage},{logPrefix}, create group [{groupName}]");
                group = DbBaseModel.addEmpty<GroupModel>(core.cpParent);
                group.name = groupName;
                group.caption = groupName;
                group.allowBulkEmail = true;
                group.ccguid = groupGuid;
                try {
                    group.save(core.cpParent);
                } catch (Exception ex) {
                    logger.Info($"{core.logCommonMessage},{logPrefix}, error creating site managers group. " + ex);
                }
            } else if (groups.Count == 1) {
                group = groups.First();
            } else {
                //
                // -- merge 2+ to the first
                group = groups.First();
                foreach (GroupModel groupDup in groups.Skip(1)) {
                    core.db.executeNonQuery("update ccMemberRules set groupid=" + group.id + " where groupid=" + groupDup.id + ";");
                    DbBaseModel.delete<GroupModel>(core.cpParent, groupDup.id);
                }
            }
            return group;
        }

        //
        //====================================================================================================
        //
        private static void verifyAdminMenus(CoreController core, string DataBuildVersion) {
            try {
                DataTable dt = core.db.executeQuery("Select ID,Name,ParentID from ccMenuEntries where (active<>0) Order By ParentID,Name");
                if (dt.Rows.Count > 0) {
                    string FieldLast = "";
                    for (var rowptr = 0; rowptr < dt.Rows.Count; rowptr++) {
                        string FieldNew = getText(dt.Rows[rowptr]["name"]) + "." + getText(dt.Rows[rowptr]["parentid"]);
                        if (FieldNew == FieldLast) {
                            int FieldRecordId = getInteger(dt.Rows[rowptr]["ID"]);
                            core.db.executeNonQuery("Update ccMenuEntries set active=0 where ID=" + FieldRecordId + ";");
                        }
                        FieldLast = FieldNew;
                    }
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// verify a simple record exists
        /// </summary>
        /// <param name="core"></param>
        /// <param name="contentName"></param>
        /// <param name="name"></param>
        /// <param name="sqlName"></param>
        /// <param name="sqlValue"></param>
        private static void verifyRecord(CoreController core, string contentName, string name, string sqlName, string sqlValue) {
            try {
                var metaData = ContentMetadataModel.createByUniqueName(core, contentName);
                DataTable dt = core.db.executeQuery("SELECT ID FROM " + metaData.tableName + " WHERE NAME=" + DbController.encodeSQLText(name) + ";");
                if (dt.Rows.Count == 0) {
                    string sql1 = "insert into " + metaData.tableName + " (active,name";
                    string sql2 = ") values (1," + DbController.encodeSQLText(name);
                    string sql3 = ")";
                    if (!string.IsNullOrEmpty(sqlName)) {
                        sql1 += "," + sqlName;
                        sql2 += "," + sqlValue;
                    }
                    core.db.executeNonQuery(sql1 + sql2 + sql3);
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        /// <summary>
        /// verify a simple record exists
        /// </summary>
        /// <param name="core"></param>
        /// <param name="contentName"></param>
        /// <param name="name"></param>
        /// <param name="sqlName"></param>
        private static void verifyRecord(CoreController core, string contentName, string name, string sqlName)
            => verifyRecord(core, contentName, name, sqlName, "");
        /// <summary>
        /// verify a simple record exists
        /// </summary>
        /// <param name="core"></param>
        /// <param name="contentName"></param>
        /// <param name="name"></param>
        private static void verifyRecord(CoreController core, string contentName, string name)
            => verifyRecord(core, contentName, name, "", "");
        //
        //====================================================================================================
        /// <summary>
        /// gaurantee db fields meet minimum requirements. Like dateTime precision
        /// </summary>
        /// <param name="core"></param>
        /// <param name="logPrefix"></param>
        private static void verifySqlfieldCompatibility(CoreController core, string logPrefix) {
            string hint = "0";
            try {
                //
                // verify Db field schema for fields handled internally (fix datatime2(0) problem -- need at least 3 digits for precision)
                var tableList = DbBaseModel.createList<TableModel>(core.cpParent, "(1=1)", "dataSourceId");
                foreach (TableModel table in tableList) {
                    hint = "1";
                    var tableSchema = TableSchemaModel.getTableSchema(core, table.name, "default");
                    hint = "2";
                    if (tableSchema != null) {
                        hint = "3";
                        foreach (TableSchemaModel.ColumnSchemaModel column in tableSchema.columns) {
                            hint = "4";
                            if (column.DATA_TYPE.ToLowerInvariant() == "datetime2" && column.DATETIME_PRECISION < 3) {
                                //
                                logger.Info($"{core.logCommonMessage},{logPrefix}, verifySqlFieldCompatibility, conversion required, table [" + table.name + "], field [" + column.COLUMN_NAME + "], reason [datetime precision too low (" + column.DATETIME_PRECISION.ToString() + ")]");
                                //
                                // these can be very long queries for big tables 
                                int sqlTimeout = core.cpParent.Db.SQLTimeout;
                                core.cpParent.Db.SQLTimeout = 1800;
                                //
                                // -- drop all indexes referencing this field (key or INCLUDE columns)
                                hint = "5";
                                var droppedKeyIndexes = new System.Collections.Generic.List<TableSchemaModel.IndexSchemaModel>();
                                foreach (TableSchemaModel.IndexSchemaModel index in tableSchema.indexes) {
                                    if (index.indexKeyList.Contains(column.COLUMN_NAME)) {
                                        droppedKeyIndexes.Add(index);
                                    }
                                }
                                core.db.dropIndexesReferencingColumn(table.name, column.COLUMN_NAME);
                                hint = "6";
                                //
                                // -- datetime2(0)...datetime2(2) need to be converted to datetime2(7)
                                // -- rename column to tempName
                                string tempName = "tempDateTime" + getRandomInteger().ToString();
                                core.db.executeNonQuery($"sp_rename '{table.name}.{column.COLUMN_NAME}', '{tempName}', 'COLUMN';");
                                core.db.executeNonQuery($"ALTER TABLE {table.name} ADD {column.COLUMN_NAME} DateTime2(7) NULL;");
                                core.db.executeNonQuery($"update {table.name} set {column.COLUMN_NAME}={tempName} ");
                                core.db.executeNonQuery($"ALTER TABLE {table.name} DROP COLUMN {tempName};");
                                //
                                hint = "7";
                                // -- recreate key-column indexes
                                foreach (var index in droppedKeyIndexes) {
                                    logger.Info($"{core.logCommonMessage},{logPrefix}, verifySqlFieldCompatibility, recreating index [{index.index_name}]");
                                    core.db.createSQLIndex(table.name, index.index_name, index.index_keys);
                                }
                                core.cpParent.Db.SQLTimeout = sqlTimeout;
                            }
                        }
                    }
                }
            } catch (Exception ex) {
                logger.Error(ex, $"hint [{hint}], {core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// One-time upgrade migration: for text-type fields where textLength is 0, read the actual
        /// database column length and set textLength if it differs from the default 255.
        /// This captures fields that were manually widened before the textLength feature existed.
        /// </summary>
        private static void verifyTextFieldLengths(CoreController core, string logPrefix) {
            try {
                //
                // -- query text-type ccFields where textLength is 0 or null, joined to get table name
                // -- type values: 2=Text, 6=File, 10=FileText, 11=FileImage, 16=FileCSS, 17=FileXML, 18=FileJavaScript, 19=Link, 20=ResourceLink
                string sql = "select f.id, f.name as fieldName, t.name as tableName"
                    + " from ccfields f"
                    + " inner join cccontent c on c.id = f.contentId"
                    + " inner join cctables t on t.id = c.contentTableId"
                    + " where (f.textLength is null or f.textLength = 0)"
                    + " and f.type in (2,6,10,11,16,17,18,19,20)";
                using DataTable dt = core.db.executeQuery(sql);
                if (!DbController.isDataTableOk(dt)) { return; }
                //
                var schemaCache = new System.Collections.Generic.Dictionary<string, TableSchemaModel>(StringComparer.InvariantCultureIgnoreCase);
                foreach (System.Data.DataRow row in dt.Rows) {
                    int fieldId = GenericController.getInteger(row["id"]);
                    string fieldName = GenericController.getText(row["fieldName"]);
                    string tableName = GenericController.getText(row["tableName"]);
                    if (string.IsNullOrEmpty(fieldName) || string.IsNullOrEmpty(tableName)) { continue; }
                    //
                    if (!schemaCache.ContainsKey(tableName)) {
                        var schema = TableSchemaModel.getTableSchema(core, tableName, "default");
                        if (schema == null) { continue; }
                        schemaCache[tableName] = schema;
                    }
                    var tableSchema = schemaCache[tableName];
                    //
                    // -- find the column
                    foreach (var column in tableSchema.columns) {
                        if (column.COLUMN_NAME.Equals(fieldName, System.StringComparison.InvariantCultureIgnoreCase)) {
                            if (column.CHARACTER_MAXIMUM_LENGTH > 0 && column.CHARACTER_MAXIMUM_LENGTH != 255) {
                                //
                                // -- actual db length differs from default, set textLength to match
                                logger.Info($"{core.logCommonMessage},{logPrefix}, verifyTextFieldLengths, setting textLength={column.CHARACTER_MAXIMUM_LENGTH} for field [{fieldName}] in table [{tableName}]");
                                core.db.executeNonQuery($"update ccfields set textLength={column.CHARACTER_MAXIMUM_LENGTH} where id={fieldId}");
                            }
                            break;
                        }
                    }
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// LongText (3), HTML (21), and HTMLCode (23) fields should be nvarchar(max) in SQL Server.
        /// If the database column is a shorter nvarchar/varchar or a legacy text/ntext, widen it to nvarchar(max).
        /// </summary>
        private static void verifyLongTextFieldsAreMax(CoreController core, string logPrefix) {
            try {
                //
                // -- query LongText, HTML, and HTMLCode fields joined to get the sql table name
                // -- type 3=LongText, 21=HTML, 23=HTMLCode
                string sql = "select f.name as fieldName, t.name as tableName"
                    + " from ccfields f"
                    + " inner join cccontent c on c.id = f.contentId"
                    + " inner join cctables t on t.id = c.contentTableId"
                    + " where f.type in (3,21,23)";
                using System.Data.DataTable dt = core.db.executeQuery(sql);
                if (!DbController.isDataTableOk(dt)) { return; }
                //
                var schemaCache = new System.Collections.Generic.Dictionary<string, TableSchemaModel>(StringComparer.InvariantCultureIgnoreCase);
                foreach (System.Data.DataRow row in dt.Rows) {
                    string fieldName = GenericController.getText(row["fieldName"]);
                    string tableName = GenericController.getText(row["tableName"]);
                    if (string.IsNullOrEmpty(fieldName) || string.IsNullOrEmpty(tableName)) { continue; }
                    //
                    if (!schemaCache.ContainsKey(tableName)) {
                        var schema = TableSchemaModel.getTableSchema(core, tableName, "default");
                        if (schema == null) { continue; }
                        schemaCache[tableName] = schema;
                    }
                    var tableSchema = schemaCache[tableName];
                    //
                    // -- find the column in the schema
                    Models.Domain.TableSchemaModel.ColumnSchemaModel matchedColumn = null;
                    foreach (var column in tableSchema.columns) {
                        if (column.COLUMN_NAME.Equals(fieldName, StringComparison.InvariantCultureIgnoreCase)) {
                            matchedColumn = column;
                            break;
                        }
                    }
                    if (matchedColumn == null) { continue; }
                    //
                    string dataType = matchedColumn.DATA_TYPE?.ToLowerInvariant() ?? "";
                    bool isNvarchar = dataType.Equals("nvarchar");
                    bool isVarchar = dataType.Equals("varchar");
                    bool isLegacyText = dataType.Equals("text");
                    bool isLegacyNtext = dataType.Equals("ntext");
                    //
                    // -- skip if column is not a text type at all
                    if (!isNvarchar && !isVarchar && !isLegacyText && !isLegacyNtext) { continue; }
                    //
                    // -- CHARACTER_MAXIMUM_LENGTH of -1 means max/unlimited, skip if already nvarchar(max)
                    if (isNvarchar && matchedColumn.CHARACTER_MAXIMUM_LENGTH == -1) { continue; }
                    //
                    // -- column needs to be widened to nvarchar(max)
                    logger.Info($"{core.logCommonMessage},{logPrefix}, widening [{tableName}].[{fieldName}] from {dataType}({matchedColumn.CHARACTER_MAXIMUM_LENGTH}) to nvarchar(max)");
                    //
                    // -- drop all indexes referencing this column (key or INCLUDE columns)
                    // -- sp_helpindex only reports key columns, so we query sys.index_columns
                    // -- to find indexes with this column as an INCLUDE column too
                    core.db.dropIndexesReferencingColumn(tableName, fieldName);
                    //
                    // -- legacy text/ntext cannot be altered directly to nvarchar(max),
                    // -- convert to varchar(max) first (SQL Server allows text->varchar(max))
                    if (isLegacyText || isLegacyNtext) {
                        core.db.executeNonQuery($"ALTER TABLE {tableName} ALTER COLUMN {fieldName} varchar(max) NULL");
                    }
                    //
                    // -- alter the column to nvarchar(max)
                    core.db.executeNonQuery($"ALTER TABLE {tableName} ALTER COLUMN {fieldName} nvarchar(max) NULL");
                    //
                    // -- do not recreate dropped indexes because the column is now
                    // -- nvarchar(max), which SQL Server does not allow as an index key
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// verify the basic languages are populated
        /// </summary>
        /// <param name="core"></param>
        public static void verifyLanguageRecords(CoreController core) {
            try {
                //
                appendUpgradeLogAddStep(core, core.appConfig.name, "VerifyLanguageRecords", "Verify Language Records.");
                //
                verifyRecord(core, "Languages", "English", "HTTP_Accept_Language", "'en'");
                verifyRecord(core, "Languages", "Spanish", "HTTP_Accept_Language", "'es'");
                verifyRecord(core, "Languages", "French", "HTTP_Accept_Language", "'fr'");
                verifyRecord(core, "Languages", "Any", "HTTP_Accept_Language", "'any'");
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// verify the basic library folders
        /// </summary>
        /// <param name="core"></param>
        private static void verifyLibraryFolders(CoreController core) {
            try {
                //
                appendUpgradeLogAddStep(core, core.appConfig.name, "VerifyLibraryFolders", "Verify Library Folders: Images and Downloads");
                DataTable dt = core.db.executeQuery("select id from cclibraryfiles");
                if (dt.Rows.Count == 0) {
                    verifyRecord(core, "Library Folders", "Images");
                    verifyRecord(core, "Library Folders", "Downloads");
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// verify library folder types
        /// </summary>
        /// <param name="core"></param>
        private static void verifyLibraryFileTypes(CoreController core) {
            try {
                //
                // Load basic records -- default images are handled in the REsource Library through the " + cdnPrefix + "config/DefaultValues.txt GetDefaultValue(key) mechanism
                if (MetadataController.getRecordIdByUniqueName(core, "Library File Types", "Image") == 0) {
                    verifyRecord(core, "Library File Types", "Image", "ExtensionList", "'GIF,JPG,JPE,JPEG,JFIF,BMP,PNG,SVG,WEBP,ICO'");
                    verifyRecord(core, "Library File Types", "Image", "IsImage", "1");
                    verifyRecord(core, "Library File Types", "Image", "IsVideo", "0");
                    verifyRecord(core, "Library File Types", "Image", "IsDownload", "0");
                    verifyRecord(core, "Library File Types", "Image", "IsFlash", "0");
                }
                if (MetadataController.getRecordIdByUniqueName(core, "Library File Types", "Video") == 0) {
                    verifyRecord(core, "Library File Types", "Video", "ExtensionList", "'ASX,AVI,WMV,MOV,MPG,MPEG,MP4,QT,RM,WEBM,MKV,M4V,FLV'");
                    verifyRecord(core, "Library File Types", "Video", "IsImage", "0");
                    verifyRecord(core, "Library File Types", "Video", "IsVideo", "1");
                    verifyRecord(core, "Library File Types", "Video", "IsDownload", "0");
                    verifyRecord(core, "Library File Types", "Video", "IsFlash", "0");
                }
                //
                if (MetadataController.getRecordIdByUniqueName(core, "Library File Types", "Audio") == 0) {
                    verifyRecord(core, "Library File Types", "Audio", "ExtensionList", "'AIF,AIFF,ASF,CDA,M4A,M4P,MP2,MP3,MPA,WAV,WMA'");
                    verifyRecord(core, "Library File Types", "Audio", "IsImage", "0");
                    verifyRecord(core, "Library File Types", "Audio", "IsVideo", "0");
                    verifyRecord(core, "Library File Types", "Audio", "IsDownload", "1");
                    verifyRecord(core, "Library File Types", "Audio", "IsFlash", "0");
                }
                //
                if (MetadataController.getRecordIdByUniqueName(core, "Library File Types", "Word") == 0) {
                    verifyRecord(core, "Library File Types", "Word", "ExtensionList", "'DOC,DOCX'");
                    verifyRecord(core, "Library File Types", "Word", "IsImage", "0");
                    verifyRecord(core, "Library File Types", "Word", "IsVideo", "0");
                    verifyRecord(core, "Library File Types", "Word", "IsDownload", "1");
                    verifyRecord(core, "Library File Types", "Word", "IsFlash", "0");
                }
                //
                if (MetadataController.getRecordIdByUniqueName(core, "Library File Types", "Flash") == 0) {
                    verifyRecord(core, "Library File Types", "Flash", "ExtensionList", "'SWF'");
                    verifyRecord(core, "Library File Types", "Flash", "IsImage", "0");
                    verifyRecord(core, "Library File Types", "Flash", "IsVideo", "0");
                    verifyRecord(core, "Library File Types", "Flash", "IsDownload", "1");
                    verifyRecord(core, "Library File Types", "Flash", "IsFlash", "1");
                }
                //
                if (MetadataController.getRecordIdByUniqueName(core, "Library File Types", "PDF") == 0) {
                    verifyRecord(core, "Library File Types", "PDF", "ExtensionList", "'PDF'");
                    verifyRecord(core, "Library File Types", "PDF", "IsImage", "0");
                    verifyRecord(core, "Library File Types", "PDF", "IsVideo", "0");
                    verifyRecord(core, "Library File Types", "PDF", "IsDownload", "1");
                    verifyRecord(core, "Library File Types", "PDF", "IsFlash", "0");
                }
                //
                if (MetadataController.getRecordIdByUniqueName(core, "Library File Types", "XLS") == 0) {
                    verifyRecord(core, "Library File Types", "Excel", "ExtensionList", "'XLS,XLSX,CSV'");
                    verifyRecord(core, "Library File Types", "Excel", "IsImage", "0");
                    verifyRecord(core, "Library File Types", "Excel", "IsVideo", "0");
                    verifyRecord(core, "Library File Types", "Excel", "IsDownload", "1");
                    verifyRecord(core, "Library File Types", "Excel", "IsFlash", "0");
                }
                //
                if (MetadataController.getRecordIdByUniqueName(core, "Library File Types", "PPT") == 0) {
                    verifyRecord(core, "Library File Types", "Power Point", "ExtensionList", "'PPT,PPS,PPTX'");
                    verifyRecord(core, "Library File Types", "Power Point", "IsImage", "0");
                    verifyRecord(core, "Library File Types", "Power Point", "IsVideo", "0");
                    verifyRecord(core, "Library File Types", "Power Point", "IsDownload", "1");
                    verifyRecord(core, "Library File Types", "Power Point", "IsFlash", "0");
                }
                //
                if (MetadataController.getRecordIdByUniqueName(core, "Library File Types", "Default") == 0) {
                    verifyRecord(core, "Library File Types", "Default", "ExtensionList", "''");
                    verifyRecord(core, "Library File Types", "Default", "IsImage", "0");
                    verifyRecord(core, "Library File Types", "Default", "IsVideo", "0");
                    verifyRecord(core, "Library File Types", "Default", "IsDownload", "1");
                    verifyRecord(core, "Library File Types", "Default", "IsFlash", "0");
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// verify a state record
        /// </summary>
        /// <param name="core"></param>
        /// <param name="Name"></param>
        /// <param name="Abbreviation"></param>
        /// <param name="SaleTax"></param>
        /// <param name="CountryID"></param>
        private static void verifyState(CoreController core, string Name, string Abbreviation, double SaleTax, int CountryID) {
            try {
                var state = DbBaseModel.createByUniqueName<StateModel>(core.cpParent, Name);
                if (state == null) state = DbBaseModel.addEmpty<StateModel>(core.cpParent);
                state.abbreviation = Abbreviation;
                state.name = Name;
                state.salesTax = SaleTax;
                state.countryId = CountryID;
                state.save(core.cpParent, 0, true);
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// verify all default states
        /// </summary>
        /// <param name="core"></param>
        public static void verifyStates(CoreController core) {
            try {
                //
                appendUpgradeLogAddStep(core, core.appConfig.name, "VerifyStates", "Verify States");
                //
                verifyCountry(core, "United States", "US");
                int CountryID = MetadataController.getRecordIdByUniqueName(core, "Countries", "United States");
                //
                verifyState(core, "Alaska", "AK", 0.0D, CountryID);
                verifyState(core, "Alabama", "AL", 0.0D, CountryID);
                verifyState(core, "Arizona", "AZ", 0.0D, CountryID);
                verifyState(core, "Arkansas", "AR", 0.0D, CountryID);
                verifyState(core, "California", "CA", 0.0D, CountryID);
                verifyState(core, "Connecticut", "CT", 0.0D, CountryID);
                verifyState(core, "Colorado", "CO", 0.0D, CountryID);
                verifyState(core, "Delaware", "DE", 0.0D, CountryID);
                verifyState(core, "District of Columbia", "DC", 0.0D, CountryID);
                verifyState(core, "Florida", "FL", 0.0D, CountryID);
                verifyState(core, "Georgia", "GA", 0.0D, CountryID);

                verifyState(core, "Hawaii", "HI", 0.0D, CountryID);
                verifyState(core, "Idaho", "ID", 0.0D, CountryID);
                verifyState(core, "Illinois", "IL", 0.0D, CountryID);
                verifyState(core, "Indiana", "IN", 0.0D, CountryID);
                verifyState(core, "Iowa", "IA", 0.0D, CountryID);
                verifyState(core, "Kansas", "KS", 0.0D, CountryID);
                verifyState(core, "Kentucky", "KY", 0.0D, CountryID);
                verifyState(core, "Louisiana", "LA", 0.0D, CountryID);
                verifyState(core, "Massachusetts", "MA", 0.0D, CountryID);
                verifyState(core, "Maine", "ME", 0.0D, CountryID);

                verifyState(core, "Maryland", "MD", 0.0D, CountryID);
                verifyState(core, "Michigan", "MI", 0.0D, CountryID);
                verifyState(core, "Minnesota", "MN", 0.0D, CountryID);
                verifyState(core, "Missouri", "MO", 0.0D, CountryID);
                verifyState(core, "Mississippi", "MS", 0.0D, CountryID);
                verifyState(core, "Montana", "MT", 0.0D, CountryID);
                verifyState(core, "North Carolina", "NC", 0.0D, CountryID);
                verifyState(core, "Nebraska", "NE", 0.0D, CountryID);
                verifyState(core, "New Hampshire", "NH", 0.0D, CountryID);
                verifyState(core, "New Mexico", "NM", 0.0D, CountryID);

                verifyState(core, "New Jersey", "NJ", 0.0D, CountryID);
                verifyState(core, "New York", "NY", 0.0D, CountryID);
                verifyState(core, "Nevada", "NV", 0.0D, CountryID);
                verifyState(core, "North Dakota", "ND", 0.0D, CountryID);
                verifyState(core, "Ohio", "OH", 0.0D, CountryID);
                verifyState(core, "Oklahoma", "OK", 0.0D, CountryID);
                verifyState(core, "Oregon", "OR", 0.0D, CountryID);
                verifyState(core, "Pennsylvania", "PA", 0.0D, CountryID);
                verifyState(core, "Rhode Island", "RI", 0.0D, CountryID);
                verifyState(core, "South Carolina", "SC", 0.0D, CountryID);

                verifyState(core, "South Dakota", "SD", 0.0D, CountryID);
                verifyState(core, "Tennessee", "TN", 0.0D, CountryID);
                verifyState(core, "Texas", "TX", 0.0D, CountryID);
                verifyState(core, "Utah", "UT", 0.0D, CountryID);
                verifyState(core, "Vermont", "VT", 0.0D, CountryID);
                verifyState(core, "Virginia", "VA", 0.045, CountryID);
                verifyState(core, "Washington", "WA", 0.0D, CountryID);
                verifyState(core, "Wisconsin", "WI", 0.0D, CountryID);
                verifyState(core, "West Virginia", "WV", 0.0D, CountryID);
                verifyState(core, "Wyoming", "WY", 0.0D, CountryID);
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// verify a country
        /// </summary>
        /// <param name="core"></param>
        /// <param name="name"></param>
        /// <param name="abbreviation"></param>
        private static void verifyCountry(CoreController core, string name, string abbreviation) {
            try {
                using (var csData = new CsModel(core)) {
                    csData.open("Countries", "name=" + DbController.encodeSQLText(name));
                    if (!csData.ok()) {
                        csData.close();
                        csData.insert("Countries");
                        if (csData.ok()) {
                            csData.set("ACTIVE", true);
                        }
                    }
                    if (csData.ok()) {
                        csData.set("NAME", encodeInitialCaps(name));
                        csData.set("Abbreviation", abbreviation);
                        if (name.ToLowerInvariant() == "united states") {
                            csData.set("DomesticShipping", 1);
                        } else {
                            csData.set("DomesticShipping", 0);
                        }
                    }
                    csData.close();
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Verify all base countries
        /// </summary>
        /// <param name="core"></param>
        public static void verifyCountries(CoreController core) {
            try {
                //
                appendUpgradeLogAddStep(core, core.appConfig.name, "VerifyCountries", "Verify Countries");
                //
                string list = core.programFiles.readFileText("DefaultCountryList.txt");
                string[] rows = stringSplit(list, Environment.NewLine);
                foreach (var row in rows) {
                    if (string.IsNullOrEmpty(row)) { continue; }
                    string[] attrs = row.Split(';');
                    if (attrs.Length < 2) { continue; }
                    verifyCountry(core, attrs[0], attrs[1]);

                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// verify default groups
        /// </summary>
        /// <param name="core"></param>
        public static void verifyDefaultGroups(CoreController core) {
            try {
                appendUpgradeLogAddStep(core, core.appConfig.name, "VerifyDefaultGroups", "Verify Default Groups");
                //
                int groupId = GroupController.add(core, "Site Managers");
                string sql = "Update ccContent Set EditorGroupID=" + DbController.encodeSQLNumber(groupId) + " where EditorGroupID is null;";
                core.db.executeNonQuery(sql);
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Verify all the core tables
        /// </summary>
        /// <param name="core"></param>
        /// <param name="logPrefix"></param>
        /// <param name="isNewBuild">if new build, basic indexes are created</param>
        /// <summary>
        /// Tables whose ORM models are loaded before or during installMetaDataMiniCollection_BuildDb.
        /// Every column defined in aoBase51.xml for these tables is created here so the upgrade
        /// can proceed without "Database missing field" errors.
        /// </summary>
        private static readonly HashSet<string> essentialTableNames = new(StringComparer.OrdinalIgnoreCase) {
            "ccDataSources",
            "ccTables",
            "ccContent",
            "ccFields",
            "ccFieldHelp",
            "ccSetup",
            "ccSortMethods",
            "ccFieldTypes",
            "ccProperties",
            "ccVisitors",
            "ccVisits",
            "ccMembers",
            "ccGroups",
            "ccMemberRules",
            "ccMenuEntries",
            "ccAggregateFunctions",
            "ccAddonCollections"
        };
        //
        //====================================================================================================
        /// <summary>
        /// Verify the essential system tables and fields exist before the collection installer runs.
        /// Reads field definitions from aoBase51.xml for the essential tables so that new fields
        /// added to the XML are automatically created without requiring manual hardcoding.
        /// Falls back to a hardcoded field list if the XML is unavailable.
        /// </summary>
        internal static void verifyBasicTables(CoreController core, string logPrefix) {
            try {
                logPrefix += "-verifyBasicTables";
                logger.Info($"{core.logCommonMessage},{logPrefix}, enter");
                //
                // -- try XML-driven approach first
                string baseCollectionXml = core.programFiles.readFileText("aoBase51.xml");
                if (!string.IsNullOrEmpty(baseCollectionXml)) {
                    try {
                        verifyBasicTables_fromXml(core, baseCollectionXml, logPrefix);
                        logger.Info($"{core.logCommonMessage},{logPrefix}, exit (XML-driven)");
                        return;
                    } catch (Exception exXml) {
                        logger.Warn($"{core.logCommonMessage},{logPrefix}, XML-driven verify failed, falling back to hardcoded: {exXml.Message}");
                    }
                } else {
                    logger.Warn($"{core.logCommonMessage},{logPrefix}, aoBase51.xml not found, falling back to hardcoded");
                }
                //
                // -- fallback: hardcoded field list (legacy approach)
                verifyBasicTables_hardcoded(core);
                logger.Info($"{core.logCommonMessage},{logPrefix}, exit (hardcoded fallback)");
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Parse aoBase51.xml and create tables/fields for essential system tables.
        /// Only processes CDef nodes whose ContentTableName is in the essentialTableNames set.
        /// </summary>
        private static void verifyBasicTables_fromXml(CoreController core, string baseCollectionXml, string logPrefix) {
            var xmlDoc = new XmlDocument { XmlResolver = null };
            xmlDoc.LoadXml(baseCollectionXml);
            //
            // -- track which essential tables were found in the XML
            var tablesProcessed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            //
            foreach (XmlNode collectionNode in xmlDoc.DocumentElement.ChildNodes) {
                if (!collectionNode.Name.Equals("CDef", StringComparison.OrdinalIgnoreCase)
                    && !collectionNode.Name.Equals("ContentDefinition", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                //
                string tableName = XmlController.getXMLAttribute(core, collectionNode, "ContentTableName", "");
                if (string.IsNullOrWhiteSpace(tableName)) { continue; }
                if (!essentialTableNames.Contains(tableName)) { continue; }
                //
                // -- essential table found, create it and all its fields
                tablesProcessed.Add(tableName);
                core.db.createSQLTable(tableName);
                //
                foreach (XmlNode fieldNode in collectionNode.ChildNodes) {
                    if (!fieldNode.Name.Equals("Field", StringComparison.OrdinalIgnoreCase)) { continue; }
                    //
                    string fieldName = XmlController.getXMLAttribute(core, fieldNode, "Name", "");
                    if (string.IsNullOrWhiteSpace(fieldName)) { continue; }
                    //
                    string fieldTypeName = XmlController.getXMLAttribute(core, fieldNode, "FieldType", "");
                    if (string.IsNullOrWhiteSpace(fieldTypeName)) { continue; }
                    //
                    var fieldTypeId = core.db.getFieldTypeIdFromFieldTypeName(fieldTypeName);
                    int textLength = GenericController.getInteger(XmlController.getXMLAttribute(core, fieldNode, "TextLength", "0"));
                    //
                    core.db.createSQLTableField(tableName, fieldName, fieldTypeId, textLength);
                }
                logger.Info($"{core.logCommonMessage},{logPrefix}, verified essential table [{tableName}] from XML");
            }
            //
            // -- verify all essential tables were found (some may not have CDef entries, like ccFieldTypes)
            foreach (string requiredTable in essentialTableNames) {
                if (!tablesProcessed.Contains(requiredTable)) {
                    logger.Info($"{core.logCommonMessage},{logPrefix}, essential table [{requiredTable}] not found in XML, creating table only");
                    core.db.createSQLTable(requiredTable);
                }
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Legacy hardcoded field verification. Used as fallback when aoBase51.xml is unavailable.
        /// </summary>
        private static void verifyBasicTables_hardcoded(CoreController core) {
            //
            core.db.createSQLTable("ccDataSources");
            core.db.createSQLTableField("ccDataSources", "username", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccDataSources", "password", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccDataSources", "connString", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccDataSources", "endpoint", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccDataSources", "dbTypeId", CPContentBaseClass.FieldTypeIdEnum.Lookup);
            core.db.createSQLTableField("ccDataSources", "secure", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            //
            core.db.createSQLTable("ccTables");
            core.db.createSQLTableField("ccTables", "DataSourceID", CPContentBaseClass.FieldTypeIdEnum.Lookup);
            //
            core.db.createSQLTable("ccContent");
            core.db.createSQLTableField("ccContent", "ContentTableID", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccContent", "AuthoringTableId", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccContent", "AllowAdd", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccContent", "AllowDelete", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccContent", "AllowWorkflowAuthoring", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccContent", "DeveloperOnly", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccContent", "AdminOnly", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccContent", "ParentId", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccContent", "DefaultSortMethodId", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccContent", "DropDownFieldList", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccContent", "EditorGroupId", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccContent", "AllowCalendarEvents", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccContent", "AllowContentTracking", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccContent", "AllowTopicRules", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccContent", "AllowContentChildTool", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccContent", "IconLink", CPContentBaseClass.FieldTypeIdEnum.Link);
            core.db.createSQLTableField("ccContent", "IconHeight", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccContent", "IconWidth", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccContent", "IconSprites", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccContent", "installedByCollectionId", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccContent", "IsBaseContent", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            //
            core.db.createSQLTable("ccFields");
            core.db.createSQLTableField("ccFields", "ContentId", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccFields", "Type", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccFields", "Caption", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccFields", "ReadOnly", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "NotEditable", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "LookupContentId", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccFields", "LookupContentSqlFilter", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccFields", "RedirectContentId", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccFields", "RedirectPath", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccFields", "RedirectId", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccFields", "HelpMessage", CPContentBaseClass.FieldTypeIdEnum.LongText);
            core.db.createSQLTableField("ccFields", "UniqueName", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "TextBuffered", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "Password", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "IndexColumn", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccFields", "IndexWidth", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccFields", "IndexSortPriority", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccFields", "IndexSortDirection", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccFields", "EditSortPriority", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccFields", "AdminOnly", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "DeveloperOnly", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "DefaultValue", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccFields", "Required", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "HTMLContent", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "Authorable", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "ManyToManyContentId", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccFields", "ManyToManyRuleContentId", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccFields", "ManyToManyRulePrimaryField", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccFields", "ManyToManyRuleSecondaryField", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccFields", "RSSTitleField", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "RSSDescriptionField", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "MemberSelectGroupId", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccFields", "EditTab", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccFields", "Scramble", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "LookupList", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccFields", "IsBaseField", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccFields", "installedByCollectionId", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccFields", "TextLength", CPContentBaseClass.FieldTypeIdEnum.Integer);
            //
            core.db.createSQLTable("ccFieldHelp");
            core.db.createSQLTableField("ccFieldHelp", "FieldID", CPContentBaseClass.FieldTypeIdEnum.Lookup);
            core.db.createSQLTableField("ccFieldHelp", "HelpDefault", CPContentBaseClass.FieldTypeIdEnum.LongText);
            core.db.createSQLTableField("ccFieldHelp", "HelpCustom", CPContentBaseClass.FieldTypeIdEnum.LongText);
            //
            core.db.createSQLTable("ccSetup");
            core.db.createSQLTableField("ccSetup", "FieldValue", CPContentBaseClass.FieldTypeIdEnum.LongText);
            core.db.createSQLTableField("ccSetup", "DeveloperOnly", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            //
            core.db.createSQLTable("ccSortMethods");
            core.db.createSQLTableField("ccSortMethods", "OrderByClause", CPContentBaseClass.FieldTypeIdEnum.Text);
            //
            core.db.createSQLTable("ccFieldTypes");
            //
            core.db.createSQLTable("ccProperties");
            core.db.createSQLTableField("ccProperties", "TypeID", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccProperties", "KeyID", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccProperties", "FieldValue", CPContentBaseClass.FieldTypeIdEnum.LongText);
            //
            core.db.createSQLTable("ccVisitors");
            core.db.createSQLTableField("ccVisitors", "MemberID", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccVisitors", "CookieSupport", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccVisitors", "Bot", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccVisitors", "Fingerprint", CPContentBaseClass.FieldTypeIdEnum.Text);
            //
            core.db.createSQLTable("ccVisits");
            core.db.createSQLTableField("ccVisits", "StartTime", CPContentBaseClass.FieldTypeIdEnum.Date);
            core.db.createSQLTableField("ccVisits", "LastVisitTime", CPContentBaseClass.FieldTypeIdEnum.Date);
            core.db.createSQLTableField("ccVisits", "TimeToLastHit", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccVisits", "VisitorID", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccVisits", "VisitorNew", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccVisits", "MemberID", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccVisits", "MemberNew", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccVisits", "REMOTE_ADDR", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccVisits", "Browser", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccVisits", "HTTP_REFERER", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccVisits", "RefererPathPage", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccVisits", "PageVisits", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccVisits", "LoginAttempts", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccVisits", "VisitAuthenticated", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccVisits", "CookieSupport", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccVisits", "Bot", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccVisits", "ExcludeFromAnalytics", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccVisits", "CanSeeAgeRestrictedContent", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccVisits", "StartDateValue", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccVisits", "StopTime", CPContentBaseClass.FieldTypeIdEnum.Date);
            core.db.createSQLTableField("ccVisits", "VerboseReporting", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccVisits", "Mobile", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            //
            core.db.createSQLTable("ccMembers");
            core.db.createSQLTableField("ccMembers", "FirstName", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccMembers", "LastName", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccMembers", "email", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccMembers", "Username", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccMembers", "Password", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccMembers", "PasswordHash", CPContentBaseClass.FieldTypeIdEnum.Text);
            core.db.createSQLTableField("ccMembers", "Admin", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccMembers", "Developer", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccMembers", "AutoLogin", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccMembers", "AllowBulkEmail", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccMembers", "ExcludeFromAnalytics", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccMembers", "Visits", CPContentBaseClass.FieldTypeIdEnum.Integer);
            core.db.createSQLTableField("ccMembers", "LastVisit", CPContentBaseClass.FieldTypeIdEnum.Date);
            core.db.createSQLTableField("ccMembers", "CreatedByVisit", CPContentBaseClass.FieldTypeIdEnum.Boolean);
            core.db.createSQLTableField("ccMembers", "LanguageID", CPContentBaseClass.FieldTypeIdEnum.Lookup);
            core.db.createSQLTableField("ccMembers", "bearerToken", CPContentBaseClass.FieldTypeIdEnum.Text);
        }
        //
        //====================================================================================================
        //
        private static void verifyManyManyDeleteTriggers(CoreController core) {
            logger.Debug($"{core.logCommonMessage},verifyManyManyDeleteTriggers not implemented");
        }
        //
        //====================================================================================================
        /// <summary>
        /// Remove duplicate navigator entries that have the same name and parentId, keeping the lowest id
        /// </summary>
        private static void removeDuplicateNavigatorEntries(CoreController core) {
            try {
                string sql = "delete from ccmenuentries where id in ("
                    + "select e.id from ccmenuentries e"
                    + " inner join ("
                    + "select name, parentid, min(id) as minId from ccmenuentries group by name, parentid having count(*) > 1"
                    + ") d on e.name = d.name and e.parentid = d.parentid and e.id > d.minId"
                    + ")";
                core.db.executeNonQuery(sql);
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        //  todo deprecate
        private static void appendUpgradeLog(CoreController core, string appName, string Method, string Message) {
            logger.Info($"{core.logCommonMessage},app [" + appName + "], Method [" + Method + "], Message [" + Message + "]");
        }
        //
        //====================================================================================================
        // todo deprecate
        private static void appendUpgradeLogAddStep(CoreController core, string appName, string Method, string Message) {
            appendUpgradeLog(core, appName, Method, Message);
        }
        //
        //====================================================================================================
        /// <summary>
        /// verify a nanigator entry
        /// </summary>
        /// <param name="core"></param>
        /// <param name="menu"></param>
        /// <param name="InstalledByCollectionID"></param>
        /// <returns></returns>
        public static int verifyNavigatorEntry(CoreController core, MetadataMiniCollectionModel.MiniCollectionMenuModel menu, int InstalledByCollectionID) {
            int returnEntry = 0;
            try {
                if (!string.IsNullOrEmpty(menu.name.Trim())) {
                    if (!string.IsNullOrWhiteSpace(menu.addonGuid)) {
                        returnEntry = 0;
                    }
                    AddonModel addon = !string.IsNullOrWhiteSpace(menu.addonGuid) ? core.cacheRuntime.addonCache.create(menu.addonGuid) : null;
                    addon ??= (!string.IsNullOrWhiteSpace(menu.addonName) ? core.cacheRuntime.addonCache.createByUniqueName(menu.addonName) : null);
                    int parentId = verifyNavigatorEntry_getParentIdFromNameSpace(core, menu.menuNameSpace);
                    int contentId = ContentMetadataModel.getContentId(core, menu.contentName);
                    //
                    // -- find existing entry by ccguid first (stable identity), then fall back to name+parentId
                    // -- DbBaseModel.create filters by active>0, but navigator entries can be inactive.
                    // -- Use direct SQL to find the id, then activate the record so create<T> can load it.
                    NavigatorEntryModel entry = null;
                    int foundId = 0;
                    string lookupMethod = "none";
                    if (!string.IsNullOrWhiteSpace(menu.guid)) {
                        string findByGuidSql = $"select top 1 id from ccmenuentries where ccguid={DbController.encodeSQLText(menu.guid)}";
                        using (DataTable dt = core.db.executeQuery(findByGuidSql)) {
                            if (dt?.Rows != null && dt.Rows.Count > 0) {
                                foundId = core.cpParent.Utils.EncodeInteger(dt.Rows[0]["id"]);
                                if (foundId > 0) { lookupMethod = "ccguid"; }
                            }
                        }
                    }
                    //
                    // -- fall back to name+parentId lookup, including inactive records to prevent duplicates
                    if (foundId == 0) {
                        string findByNameSql = $"select top 1 id from ccmenuentries where (name={DbController.encodeSQLText(menu.name)}) and (parentid={parentId}) order by id";
                        using (DataTable dt = core.db.executeQuery(findByNameSql)) {
                            if (dt?.Rows != null && dt.Rows.Count > 0) {
                                foundId = core.cpParent.Utils.EncodeInteger(dt.Rows[0]["id"]);
                                if (foundId > 0) { lookupMethod = "name+parentId"; }
                            }
                        }
                    }
                    if (foundId > 0) {
                        //
                        // -- ensure the record is active so DbBaseModel.create can load it
                        core.db.executeNonQuery($"update ccmenuentries set active=1 where id={foundId} and active=0");
                        entry = DbBaseModel.create<NavigatorEntryModel>(core.cpParent, foundId);
                    }
                    if (entry == null) {
                        entry = DbBaseModel.addEmpty<NavigatorEntryModel>(core.cpParent);
                        lookupMethod = "addEmpty";
                        logger.Info($"{core.logCommonMessage}, verifyNavigatorEntry, created new record, menu [{menu.name}], guid [{menu.guid}], new id [{entry.id}]");
                    }
                    logger.Info($"{core.logCommonMessage}, verifyNavigatorEntry, resolved via [{lookupMethod}], menu [{menu.name}], guid [{menu.guid}], entry.id [{entry.id}]");
                    //
                    // -- always update name and parentId to match the collection definition
                    entry.name = menu.name.Trim();
                    entry.parentId = parentId;
                    if (contentId <= 0) {
                        entry.contentId = 0;
                    } else {
                        entry.contentId = contentId;
                    }
                    entry.linkPage = menu.linkPage;
                    entry.sortOrder = menu.sortOrder;
                    entry.adminOnly = menu.adminOnly;
                    entry.developerOnly = menu.developerOnly;
                    entry.newWindow = menu.newWindow;
                    entry.active = menu.active;
                    entry.addonId = addon == null ? 0 : addon.id;
                    entry.ccguid = menu.guid;
                    entry.navIconTitle = menu.navIconTitle;
                    entry.navIconType = getListIndex(menu.navIconType, NavIconTypeList);
                    entry.installedByCollectionId = InstalledByCollectionID;
                    entry.save(core.cpParent);
                    returnEntry = entry.id;
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}, verifyNavigatorEntry, menu name [{menu.name}], guid [{menu.guid}], namespace [{menu.menuNameSpace}]");
            }
            return returnEntry;
        }
        //====================================================================================================
        /// <summary>
        /// get navigator id from namespace
        /// </summary>
        /// <param name="core"></param>
        /// <param name="menuNameSpace"></param>
        /// <returns></returns>
        public static int verifyNavigatorEntry_getParentIdFromNameSpace(CoreController core, string menuNameSpace) {
            int parentRecordId = 0;
            try {
                if (!string.IsNullOrEmpty(menuNameSpace)) {
                    string[] parents = menuNameSpace.Trim().Split('.');
                    foreach (var parent in parents) {
                        string recordName = parent.Trim();
                        if (!string.IsNullOrEmpty(recordName)) {
                            string Criteria = "(name=" + DbController.encodeSQLText(recordName) + ")";
                            if (parentRecordId == 0) {
                                Criteria += "and((Parentid is null)or(Parentid=0))";
                            } else {
                                Criteria += "and(Parentid=" + parentRecordId + ")";
                            }
                            int RecordId = 0;
                            using (var csData = new CsModel(core)) {
                                csData.open(NavigatorEntryModel.tableMetadata.contentName, Criteria, "ID", true, 0, "ID", 1);
                                if (csData.ok()) {
                                    RecordId = csData.getInteger("ID");
                                }
                                csData.close();
                                if (RecordId == 0) {
                                    csData.insert(NavigatorEntryModel.tableMetadata.contentName);
                                    if (csData.ok()) {
                                        RecordId = csData.getInteger("ID");
                                        csData.set("name", recordName);
                                        csData.set("parentID", parentRecordId);
                                    }
                                }
                            }
                            parentRecordId = RecordId;
                        }
                    }
                }
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
            return parentRecordId;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Create an entry in the Sort Methods Table
        /// </summary>
        internal static void verifySortMethod(CoreController core, string name, string orderByCriteria) {
            try {
                //
                NameValueCollection sqlList = new() {
                    { "name", DbController.encodeSQLText(name) },
                    { "orderbyclause", DbController.encodeSQLText(orderByCriteria) }
                };
                //
                using (DataTable dt = core.db.openTable("ccSortMethods", "name=" + DbController.encodeSQLText(name), "id", "id", 1, 1)) {
                    if (dt?.Rows is not null && dt.Rows.Count > 0) {
                        //
                        // update sort method
                        int recordId = getInteger(dt.Rows[0]["id"]);
                        core.db.update("ccsortmethods", "id=" + recordId.ToString(), sqlList);
                        DbBaseModel.invalidateCacheOfRecord<SortMethodModelx>(core.cpParent, recordId);
                        return;
                    }
                }
                //
                // Create the new sort method
                core.db.insert("ccSortMethods", sqlList, 0);
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        //
        public static void verifySortMethods(CoreController core) {
            try {
                //
                logger.Info($"{core.logCommonMessage},Verify Sort Records");
                //
                verifySortMethod(core, "By Name", "Name");
                verifySortMethod(core, "By Alpha Sort Order Field", "SortOrder");
                verifySortMethod(core, "By Date", "DateAdded");
                verifySortMethod(core, "By Date Reverse", "DateAdded Desc");
                verifySortMethod(core, "By Alpha Sort Order Then Oldest First", "SortOrder,ID");
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Get a ContentID from the ContentName using just the tables
        /// </summary>
        internal static void verifyContentFieldTypes(CoreController core) {
            try {
                //
                int RowsFound = 0;
                bool TableBad = false;
                using (DataTable rs = core.db.executeQuery("Select ID from ccFieldTypes order by id")) {
                    if (!DbController.isDataTableOk(rs)) {
                        //
                        // problem
                        //
                        TableBad = true;
                    } else {
                        //
                        // Verify the records that are there
                        //
                        RowsFound = 0;
                        foreach (DataRow dr in rs.Rows) {
                            RowsFound = RowsFound + 1;
                            if (RowsFound != getInteger(dr["ID"])) {
                                //
                                // Bad Table
                                //
                                TableBad = true;
                                break;
                            }
                        }
                    }

                }
                //
                // ----- Replace table if needed
                //
                if (TableBad) {
                    core.db.deleteTable("ccFieldTypes");
                    core.db.createSQLTable("ccFieldTypes");
                    RowsFound = 0;
                }
                //
                // ----- Add the number of rows needed
                //
                int RowsNeeded = Enum.GetNames(typeof(CPContentBaseClass.FieldTypeIdEnum)).Length - RowsFound;
                if (RowsNeeded > 0) {
                    int CId = ContentMetadataModel.getContentId(core, "Content Field Types");
                    if (CId <= 0) {
                        //
                        // Problem
                        //
                        logger.Error(new GenericException("Content Field Types content definition was not found"), $"{core.logCommonMessage}");
                    } else {
                        while (RowsNeeded > 0) {
                            core.db.executeNonQuery("Insert into ccFieldTypes (active,contentcontrolid)values(1," + CId + ")");
                            RowsNeeded = RowsNeeded - 1;
                        }
                    }
                }
                //
                // ----- Update the Names of each row
                //
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='Integer' where ID=1;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='Text' where ID=2;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='LongText' where ID=3;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='Boolean' where ID=4;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='Date' where ID=5;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='File' where ID=6;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='Lookup' where ID=7;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='Redirect' where ID=8;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='Currency' where ID=9;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='TextFile' where ID=10;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='Image' where ID=11;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='Float' where ID=12;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='AutoIncrement' where ID=13;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='ManyToMany' where ID=14;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='Member Select' where ID=15;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='CSS File' where ID=16;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='XML File' where ID=17;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='Javascript File' where ID=18;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='Link' where ID=19;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='Resource Link' where ID=20;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='HTML' where ID=21;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='HTML File' where ID=22;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='HTML Code' where ID=23;");
                core.db.executeNonQuery("Update ccFieldTypes Set active=1,Name='HTML Code File' where ID=24;");
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        //
        public static void verifyBasicWebSiteData(CoreController core) {
            //
            // -- determine primary domain
            string primaryDomain = core.appConfig.name;
            var domain = DbBaseModel.createByUniqueName<DomainModel>(core.cpParent, primaryDomain);
            if (domain == null) {
                domain = DbBaseModel.addDefault<DomainModel>(core.cpParent, ContentMetadataModel.getDefaultValueDict(core, "domains"));
                domain.name = primaryDomain;
            }
            //
            // -- Landing Page
            PageContentModel landingPage = DbBaseModel.create<PageContentModel>(core.cpParent, defaultLandingPageGuid);
            if (landingPage == null) {
                landingPage = DbBaseModel.addDefault<PageContentModel>(core.cpParent, ContentMetadataModel.getDefaultValueDict(core, "page content"));
                landingPage.name = "Home";
                landingPage.ccguid = defaultLandingPageGuid;
            }
            //
            // -- default template
            PageTemplateModel defaultTemplate = DbBaseModel.create<PageTemplateModel>(core.cpParent, singleColumnTemplateGuid);
            if (defaultTemplate == null) {
                // -- did not install correctly, build a placeholder
                // -- create content, never update content
                defaultTemplate = DbBaseModel.addDefault<PageTemplateModel>(core.cpParent);
                defaultTemplate.bodyHTML = Properties.Resources.DefaultTemplateHtml;
                defaultTemplate.name = singleColumnTemplateName;
                defaultTemplate.ccguid = singleColumnTemplateGuid;
                defaultTemplate.save(core.cpParent);
                core.doc.pageController.template = defaultTemplate;
            }
            //
            // -- verify menu record
            var menu = DbBaseModel.create<MenuModel>(core.cpParent, "Header Nav Menu");
            if (menu == null) {
                menu = DbBaseModel.addDefault<MenuModel>(core.cpParent, ContentMetadataModel.getDefaultValueDict(core, "Menus"));
                menu.ccguid = "Header Nav Menu";
                menu.name = "Header Nav Menu";
                menu.save(core.cpParent);
            }
            //
            // -- create menu record
            var menuPageRule = DbBaseModel.createFirstOfList<MenuPageRuleModel>(core.cpParent, "(menuid=" + menu.id + ")and(pageid=" + landingPage.id + ")", "id");
            if (menuPageRule == null) {
                menuPageRule = DbBaseModel.addDefault<MenuPageRuleModel>(core.cpParent, ContentMetadataModel.getDefaultValueDict(core, "Menu Page Rules"));
                menuPageRule.menuId = menu.id;
                menuPageRule.pageId = landingPage.id;
                menuPageRule.save(core.cpParent);
            }
            //
            // -- update domain
            domain.defaultTemplateId = defaultTemplate.id;
            domain.name = primaryDomain;
            domain.pageNotFoundPageId = landingPage.id;
            domain.rootPageId = landingPage.id;
            domain.typeId = (int)DomainModel.DomainTypeEnum.Normal;
            domain.visited = false;
            domain.save(core.cpParent);
            //
            landingPage.templateId = defaultTemplate.id;
            //
            // -- For new v5 sites, set addonList directly with placeholder GUIDs.
            // -- The Design Blocks collection will create the actual dbText records when installed.
            // -- For v4 upgrades, convertPageContentToAddonList() is called from migrateData().
            string textBlockInstanceGuid = GenericController.getGUID();
            string childListInstanceGuid = GenericController.getGUID();
            string addonList = Resources.defaultAddonListJson
                .replace("{textBlockInstanceGuid}", textBlockInstanceGuid, StringComparison.InvariantCulture)
                .replace("{childListInstanceGuid}", childListInstanceGuid, StringComparison.InvariantCulture);
            landingPage.addonList = addonList;
            landingPage.save(core.cpParent);
            //
            if (core.siteProperties.getInteger("LandingPageID", landingPage.id) == 0) {
                core.siteProperties.setProperty("LandingPageID", landingPage.id);
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// add and upgrade layouts used in base platform
        /// </summary>
        /// <param name="core"></param>
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }
}
