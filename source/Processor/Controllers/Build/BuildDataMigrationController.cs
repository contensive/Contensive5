using Contensive.BaseClasses;
using Contensive.Models.Db;
using Contensive.Processor.Models;
using Contensive.Processor.Models.Domain;
using Contensive.Processor.Properties;
using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Contensive.Processor.Controllers.Build {
    //
    //====================================================================================================
    /// <summary>
    /// static class controller
    /// </summary>
    public class BuildDataMigrationController : IDisposable {
        //
        //====================================================================================================
        /// <summary>
        /// When breaking changes are required for data, update them here.
        /// Each step runs if the database is older than the step's version, and sets the database to that version only if the step
        /// passes. A step that fails throws. That stops the steps after it, and the next upgrade continues with the failed step.
        /// So do not catch and continue in a step, unless the work is optional, and make each step safe to repeat.
        /// </summary>
        /// <param name="core"></param>
        /// <param name="DataBuildVersion"></param>
        /// <param name="logPrefix"></param>
        /// <param name="errorMessage">why the migration stopped, empty if it did not</param>
        /// <returns>true if every step passed</returns>
        public static bool migrateData(CoreController core, string DataBuildVersion, string logPrefix, out string errorMessage) {
            errorMessage = "";
            try {
                CPClass cp = core.cpParent;
                //
                // -- Roll the style sheet cache if it is setup
                core.siteProperties.setProperty("StylesheetSerialNumber", (-1).ToString());
                //
                // -- verify ID is primary key on all tables with an id
                foreach (TableModel table in DbBaseModel.createList<TableModel>(cp)) {
                    //
                    // -- hack, ccformset, ccforms, ccformfields were converted in designblocks but not removed
                    // -- should be removed by that collection, just avoid the error here
                    if (table.name.Equals("ccformsets", StringComparison.InvariantCultureIgnoreCase)) { continue; }
                    if (table.name.Equals("ccforms", StringComparison.InvariantCultureIgnoreCase)) { continue; }
                    if (table.name.Equals("ccformfields", StringComparison.InvariantCultureIgnoreCase)) { continue; }
                    if (table.name.Equals("ccuserformresponse", StringComparison.InvariantCultureIgnoreCase)) { continue; }
                    //
                    if (!string.IsNullOrWhiteSpace(table.name)) {
                        bool tableHasId = false;
                        {
                            //
                            // -- verify table as an id field
                            string sql = "SELECT name FROM sys.columns WHERE Name = N'ID' AND Object_ID = Object_ID(N'ccmembers')";
                            DataTable dt = cp.Db.ExecuteQuery(sql);
                            if (dt != null) {
                                tableHasId = !dt.Rows.Equals(0);
                            }
                        }
                        if (tableHasId) {
                            //
                            // -- table has id field, make sure it is primary key
                            string sql = ""
                                + " select Col.Column_Name"
                                + " from INFORMATION_SCHEMA.TABLE_CONSTRAINTS Tab, INFORMATION_SCHEMA.CONSTRAINT_COLUMN_USAGE Col"
                                + " where (Col.Constraint_Name = Tab.Constraint_Name) AND (Col.Table_Name = Tab.Table_Name) AND (Constraint_Type = 'PRIMARY KEY') AND (Col.Table_Name = '" + table.name + "')";
                            bool idPrimaryKeyFound = false;
                            foreach (DataRow dr in core.db.executeQuery(sql).Rows) {
                                if (GenericController.getText(dr["Column_Name"]).ToLower().Equals("id")) {
                                    idPrimaryKeyFound = true;
                                    break;
                                }
                            }
                            if (!idPrimaryKeyFound) {
                                try {
                                    core.db.executeNonQuery("alter table " + table.name + " add primary key (ID)");
                                } catch (Exception ex) {
                                    logger.Error($"{core.logCommonMessage}", ex, "Content Table [" + table.name + "] does not include column ID. Exception happened while adding column and setting it primarykey.");
                                }
                            }
                        }
                    }
                }
                //
                // -- continue only if a previous build exists
                if (!string.IsNullOrEmpty(DataBuildVersion)) {
                    //
                    // -- 4.1 to 5 conversions
                    if (GenericController.versionIsOlder(DataBuildVersion, "4.1")) {
                        //
                        // -- create Data Migration Assets collection
                        var migrationCollection = DbBaseModel.createByUniqueName<AddonCollectionModel>(cp, "Data Migration Assets");
                        if (migrationCollection == null) {
                            migrationCollection = DbBaseModel.addDefault<AddonCollectionModel>(cp);
                            migrationCollection.name = "Data Migration Assets";
                        }
                        //
                        // -- remove all addon content fieldtype rules
                        DbBaseModel.deleteRows<AddonContentFieldTypeRulesModel>(cp, "(1=1)");
                        //
                        // -- delete /admin www subfolder
                        core.wwwFiles.deleteFolder("admin");
                        //
                        // -- delete .asp and .php files
                        foreach (CPFileSystemBaseClass.FileDetail file in core.wwwFiles.getFileList("")) {
                            if (file == null) { continue; }
                            if (string.IsNullOrWhiteSpace(file.Name)) { continue; }
                            if (file.Name.Length < 4) { continue; }
                            string extension = System.IO.Path.GetExtension(file.Name).ToLower(CultureInfo.InvariantCulture);
                            if (extension == ".php" || extension == ".asp") {
                                core.wwwFiles.deleteFile(file.Name);
                            }
                        }
                        //
                        // -- create www /cclib folder and copy in legacy resources
                        core.programFiles.copyFile("cclib.zip", "cclib.zip", core.wwwFiles);
                        core.wwwFiles.unzipFile("cclib.zip");
                        //
                        // -- remove all the old menu entries and leave the navigation entries
                        var navContent = DbBaseModel.createByUniqueName<ContentModel>(cp, NavigatorEntryModel.tableMetadata.contentName);
                        if (navContent != null) {
                            core.db.executeNonQuery("delete from ccMenuEntries where ((contentcontrolid<>0)and(contentcontrolid<>" + navContent.id + ")and(contentcontrolid is not null))");
                        }
                        //
                        // -- reinstall newest font-awesome collection
                        installCollectionFromLibrary(core, Constants.fontAwesomeCollectionGuid, "Font Awesome", logPrefix);
                        //
                        // -- reinstall newest redactor collection
                        installCollectionFromLibrary(core, Constants.redactorCollectionGuid, "Redactor", logPrefix);
                        //
                        string sql = "";
                        //
                        // -- create page menus from section menus
                        using (var cs = new CsModel(core)) {
                            sql = "select m.name as menuName, m.id as menuId, p.name as pageName, p.id as pageId, s.name as sectionName, m.*"
                                + " from ccDynamicMenus m"
                                + " left join ccDynamicMenuSectionRules r on r.DynamicMenuId = m.id"
                                + " left join ccSections s on s.id = r.SectionID"
                                + " left join ccPageContent p on p.id = s.RootPageID"
                                + " where (p.id is not null)and(s.active>0)"
                                + " order by m.id, s.sortorder,s.id";
                            if (cs.openSql(sql)) {
                                int sortOrder = 0;
                                do {
                                    string menuName = cs.getText("menuName");
                                    if (!string.IsNullOrWhiteSpace(menuName)) {
                                        var menu = DbBaseModel.createByUniqueName<MenuModel>(cp, menuName);
                                        if (menu == null) {
                                            menu = DbBaseModel.addEmpty<MenuModel>(cp);
                                            menu.name = menuName;
                                            try {
                                                menu.classItemActive = cs.getText("classItemActive");
                                                menu.classItemFirst = cs.getText("classItemFirst");
                                                menu.classItemHover = cs.getText("classItemHover");
                                                menu.classItemLast = cs.getText("classItemLast");
                                                menu.classTierAnchor = cs.getText("classTierItem");
                                                menu.classTierItem = cs.getText("classTierItem");
                                                menu.classTierList = cs.getText("classTierList");
                                                menu.classTopAnchor = cs.getText("classTopItem");
                                                menu.classTopItem = cs.getText("classTopItem");
                                                menu.classTopList = cs.getText("classTopList");
                                                menu.classTopWrapper = cs.getText("classTopWrapper");
                                            } catch (Exception ex) {
                                                logger.Error($"{core.logCommonMessage}", ex, "migrateData error populating menu from dynamic menu.");
                                            }
                                            menu.save(cp);
                                        }
                                        //
                                        // -- set the root page's menuHeadline to the section name
                                        var page = DbBaseModel.create<PageContentModel>(cp, cs.getInteger("pageId"));
                                        if (page != null) {
                                            page.menuHeadline = cs.getText("sectionName");
                                            page.save(cp);
                                            //
                                            // -- create a menu-page rule to attach this page to the menu in the current order
                                            var menuPageRule = DbBaseModel.addEmpty<MenuPageRuleModel>(cp);
                                            if (menuPageRule != null) {
                                                menuPageRule.name = "Created from v4.1 menu sections " + core.dateTimeNowMockable.ToString();
                                                menuPageRule.pageId = page.id;
                                                menuPageRule.menuId = menu.id;
                                                menuPageRule.active = true;
                                                menuPageRule.sortOrder = sortOrder.ToString().PadLeft(4, '0');
                                                menuPageRule.save(cp);
                                                sortOrder += 10;
                                            }
                                        }
                                    }
                                    cs.goNext();
                                } while (cs.ok());
                            }
                        }
                        //
                        // -- create a theme addon for each template for styles and meta content
                        using (var csTemplate = cp.CSNew()) {
                            if (csTemplate.Open("page templates")) {
                                do {
                                    int templateId = csTemplate.GetInteger("id");
                                    string templateStylePrepend = "";
                                    string templateStyles = csTemplate.GetText("StylesFilename");
                                    //
                                    // -- add shared styles to the template stylesheet
                                    using (var csStyleRule = cp.CSNew()) {
                                        if (csStyleRule.Open("shared styles template rules", "(TemplateID=" + templateId + ")")) {
                                            do {
                                                int sharedStyleId = csStyleRule.GetInteger("styleid");
                                                using (var csStyle = cp.CSNew()) {
                                                    if (csStyleRule.Open("shared styles", "(id=" + sharedStyleId + ")")) {
                                                        //
                                                        // -- prepend lines beginning with @ t
                                                        string styles = csStyleRule.GetText("StyleFilename");
                                                        if (!string.IsNullOrWhiteSpace(styles)) {
                                                            //
                                                            // -- trim off leading spaces, newlines, comments
                                                            styles = styles.Trim();
                                                            while (!string.IsNullOrWhiteSpace(styles) && styles.Substring(0, 1).Equals("@")) {
                                                                if (styles.IndexOf(Environment.NewLine) >= 0) {
                                                                    templateStylePrepend += styles.Substring(0, styles.IndexOf(Environment.NewLine));
                                                                    styles = styles.Substring(styles.IndexOf(Environment.NewLine) + 1).Trim();
                                                                } else {
                                                                    templateStylePrepend += styles;
                                                                    styles = string.Empty;
                                                                }
                                                            };
                                                            templateStyles += Environment.NewLine + styles;
                                                        }
                                                    }
                                                }
                                                csStyleRule.GoNext();
                                            } while (csStyleRule.OK());
                                        }
                                    }
                                    // 
                                    // -- create an addon
                                    var themeAddon = DbBaseModel.addDefault<AddonModel>(cp);
                                    themeAddon.name = "Theme assets for template " + csTemplate.GetText("name");
                                    themeAddon.otherHeadTags = csTemplate.GetText("otherheadtags");
                                    //themeAddon.javaScriptBodyEnd = csTemplate.GetText("jsendbody");
                                    themeAddon.stylesFilename.content = templateStylePrepend + Environment.NewLine + templateStyles;
                                    themeAddon.collectionId = migrationCollection.id;
                                    themeAddon.save(cp);
                                    // 
                                    // -- create an addon template rule to set dependency
                                    var rule = DbBaseModel.addEmpty<AddonTemplateRuleModel>(cp);
                                    rule.addonId = themeAddon.id;
                                    rule.templateId = templateId;
                                    rule.save(cp);
                                    //
                                    csTemplate.GoNext();
                                } while (csTemplate.OK());

                            }
                        }
                        //
                        // -- reset the html minify so it is easier to resolve other issues
                        core.siteProperties.setProperty("ALLOW HTML MINIFY", false);
                        //
                        // -- remove contentcategoryid from all edit page
                        cp.Db.ExecuteNonQuery("update ccfields set Authorable=0 where name='contentcategoryid'");
                        cp.Db.ExecuteNonQuery("update ccfields set Authorable=0 where name='editsourceid'");
                        cp.Db.ExecuteNonQuery("update ccfields set Authorable=0 where name='editarchive'");
                        cp.Db.ExecuteNonQuery("update ccfields set Authorable=0 where name='editblank'");
                        //
                        // -- remove legacy workflow fields
                        UpgradeController.dropLegacyWorkflowField(core, "editsourceid");
                        cp.Db.ExecuteNonQuery("delete from ccfields where name='editsourceid'");
                        //
                        UpgradeController.dropLegacyWorkflowField(core, "editblank");
                        cp.Db.ExecuteNonQuery("delete from ccfields where name='editblank'");
                        //
                        UpgradeController.dropLegacyWorkflowField(core, "editarchive");
                        cp.Db.ExecuteNonQuery("delete from ccfields where name='editarchive'");
                        //
                        UpgradeController.dropLegacyWorkflowField(core, "contentcategoryid");
                        cp.Db.ExecuteNonQuery("delete from ccfields where name='contentcategoryid'");
                        //
                        //
                        // -- end of 4.1 to 5 conversion
                        core.siteProperties.dataBuildVersion = "4.1";
                    }
                    //
                    // -- 5.19.1223 conversion -- render AddonList no copyFilename
                    if (GenericController.versionIsOlder(DataBuildVersion, "5.19.1223")) {
                        //
                        // -- verify design block installation
                        if (!cp.Db.IsTable("dbtext")) {
                            installCollectionFromLibrary(core, Constants.designBlockCollectionGuid, "Design Blocks", logPrefix);
                        }
                        //
                        // -- add a text block and childPageList to every page without an addonlist
                        foreach (var page in DbBaseModel.createList<PageContentModel>(cp, "(addonList is null)")) {
                            convertPageContentToAddonList(core, page);
                        }
                        core.siteProperties.setProperty("PageController Render Legacy Copy", false);
                        core.siteProperties.dataBuildVersion = "5.19.1223";
                    }
                    //
                    // -- 5.2005.9.4 conversion -- collections incorrectly marked not-updateable - mark all except themes (templates)
                    if (GenericController.versionIsOlder(DataBuildVersion, "5.2005.9.4")) {
                        //
                        // -- 
                        cp.Db.ExecuteNonQuery("update ccaddoncollections set updatable=1 where name not like '%theme%'");
                        core.siteProperties.dataBuildVersion = "5.2005.9.4";
                    }
                    //
                    // -- 5.2005.19.1 conversion -- rename site property EmailUrlRootRelativePrefix to LocalFileModeProtocolDomain
                    if (GenericController.versionIsOlder(DataBuildVersion, "5.2005.19.1")) {
                        //
                        // -- 
                        if (string.IsNullOrWhiteSpace(cp.Site.GetText("webAddressProtocolDomain"))) {
                            cp.Site.SetProperty("webAddressProtocolDomain", cp.Site.GetText("EmailUrlRootRelativePrefix"));
                        }
                        core.siteProperties.dataBuildVersion = "5.2005.19.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "22.3.15.4")) {
                        //
                        // -- delete legacy corehelp collection. Created with fields that have only field name, legacy install layed collections over the application collection
                        //    new install loads fields directly from collection, which coreHelp then marks all fields inactive.
                        core.db.delete("ccaddoncollections", "{6e905db1-d3f0-40af-aac4-4bd78e680fae}");
                        //
                        // -- 21.12.29.0 - delete Edit Settigns (af=43)
                        core.db.delete("ccmenuentries", "{5F714C38-A5EB-4BFC-86BB-9DAA2C5F113E}");
                        //
                        // -- 22.3.13.22 -- sort orders were installed incorrectly
                        core.db.executeNonQuery("delete from ccSortMethods where name is null");
                        core.db.executeNonQuery("update ccSortMethods set ccguid='{97128516-AEDF-4B6C-BC56-F6EAA4C3AA78}' where name='By Name'");
                        core.db.executeNonQuery("update ccSortMethods set ccguid='{61ACDEA0-6E26-478F-9050-20D8C1F9D7B4}' where name='By Alpha Sort Order Field'");
                        core.db.executeNonQuery("update ccSortMethods set ccguid='{25B0724D-CB5C-45C5-98C5-FCA2EC941132}' where name='By Date'");
                        core.db.executeNonQuery("update ccSortMethods set ccguid='{FC3889B7-8624-437A-A6E5-A628D93D73CA}' where name='By Date Reverse'");
                        core.db.executeNonQuery("update ccSortMethods set ccguid='{73B4559E-0995-4E6F-8981-B116FA0E0A5F}' where name='By Alpha Sort Order Then Oldest First'");
                        //
                        // -- 22.3.14.1 -- convert activity log message from text to longtext
                        core.db.executeNonQuery("update ccfields set type=" + (int)CPContentBaseClass.FieldTypeIdEnum.LongText + " where name='Message' and contentid=" + cp.Content.GetID("activity log"));
                        //
                        // -- 22.3.15.4 -- addon category 'containers' has incorrect guid
                        core.db.executeNonQuery("update ccAddonCategories set ccguid='{bc311ad8-fcae-4228-800d-e432733fdf3e}' where name='Containers'");
                        core.siteProperties.dataBuildVersion = "22.3.15.4";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "22.4.14.1")) {
                        //
                        // -- early data migration created duplicate indexes with this format - ccEmailDrops$ccEmailDropsContentControlID
                        foreach (TableModel table in DbBaseModel.createList<TableModel>(cp)) {
                            string tableName = table.name;
                            if (string.IsNullOrEmpty(tableName)) { continue; }
                            if (!Regex.IsMatch(tableName, @"^[a-zA-Z0-9_]+$")) { continue; }
                            if (!cp.Db.IsTable(tableName)) { continue; }
                            cp.Db.ExecuteNonQuery($"DROP INDEX IF EXISTS [{tableName}${tableName}ID] ON [{tableName}]");
                            cp.Db.ExecuteNonQuery($"DROP INDEX IF EXISTS [{tableName}${tableName}Name] ON [{tableName}]");
                            cp.Db.ExecuteNonQuery($"DROP INDEX IF EXISTS [{tableName}${tableName}Active] ON [{tableName}]");
                            cp.Db.ExecuteNonQuery($"DROP INDEX IF EXISTS [{tableName}${tableName}ccGuid] ON [{tableName}]");
                            cp.Db.ExecuteNonQuery($"DROP INDEX IF EXISTS [{tableName}${tableName}ContentControlID] ON [{tableName}]");
                            cp.Db.ExecuteNonQuery($"DROP INDEX IF EXISTS [{tableName}${tableName}CreateKey] ON [{tableName}]");
                            cp.Db.ExecuteNonQuery($"DROP INDEX IF EXISTS [{tableName}${tableName}SortOrder] ON [{tableName}]");
                            cp.Db.ExecuteNonQuery($"DROP INDEX IF EXISTS [{tableName}${tableName}DateAdded] ON [{tableName}]");
                            cp.Db.ExecuteNonQuery($"DROP INDEX IF EXISTS [{tableName}${tableName}ModifiedDate] ON [{tableName}]");
                            cp.Db.ExecuteNonQuery($"DROP INDEX IF EXISTS [{tableName}${tableName}CreatedBy] ON [{tableName}]");
                            cp.Db.ExecuteNonQuery($"DROP INDEX IF EXISTS [{tableName}${tableName}ModifiedBy] ON [{tableName}]");
                            cp.Db.ExecuteNonQuery($"DROP INDEX IF EXISTS [{tableName}${tableName}ContentCategoryID] ON [{tableName}]");
                            cp.Db.ExecuteNonQuery($"DROP INDEX IF EXISTS [{tableName}${tableName}EditsourceID] ON [{tableName}]");
                        }
                        core.siteProperties.dataBuildVersion = "22.4.14.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "22.8.12.1")) {
                        //
                        // -- import old smtp bounce list and update emailBounceList table
                        string blockList = core.privateFiles.readFileText("Config\\SMTPBlockList.txt");
                        blockList += core.cdnFiles.readFileText("Config\\SMTPBlockList_" + core.appConfig.name + ".txt");
                        foreach (var row in blockList.Split(Environment.NewLine.ToCharArray(), StringSplitOptions.RemoveEmptyEntries)) {
                            string[] rowParts = row.Split('\t');
                            //
                            // -- skip rows added before this step failed
                            if (DbBaseModel.createByUniqueName<EmailBounceListModel>(cp, rowParts[0]) != null) { continue; }
                            var record = DbBaseModel.addDefault<EmailBounceListModel>(cp);
                            record.name = rowParts[0];
                            record.email = EmailController.getSimpleEmailFromFriendlyEmail(cp, record.name);
                            record.details = (rowParts.Length > 1 ? rowParts[1] : "") + ", user requested to be unsubscribed.";
                            record.save(cp);
                        }
                        core.privateFiles.renameFile("Config\\SMTPBlockList.txt", "Legacy_SMTPBlockList.txt");
                        core.cdnFiles.renameFile("Config\\SMTPBlockList_" + core.appConfig.name + ".txt", "Legacy_SMTPBlockList_" + core.appConfig.name + ".txt");
                        core.siteProperties.dataBuildVersion = "22.8.12.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "22.11.27.5")) {
                        //
                        // -- minify addon styles and javascript
                        foreach (var addon in DbBaseModel.createList<AddonModel>(cp)) {
                            try {
                                MinifyController.minifyAddon(core, addon);
                            } catch (Exception ex) {
                                logger.Warn(ex, $"{core.logCommonMessage},Warning during upgrade, data migration, build addon css and js minification, addon [" + addon.id + ", " + addon.name + "]");
                            }
                        }
                        core.siteProperties.dataBuildVersion = "22.11.27.5";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "23.2.25.1")) {
                        //
                        // -- default content populated 
                        core.db.executeNonQuery("update ccPageContent set customblockmessage=null where customblockmessage like '%<%'");
                        core.siteProperties.dataBuildVersion = "23.2.25.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "23.7.21.1")) {
                        //
                        // -- remove all addons with active-x components
                        core.db.executeNonQuery("delete from ccaggregatefunctions where (objectprogramid is not null)or(objectprogramid='')");
                        // -- no, cannot remove field because it fails old collection installs (and it must be removed from model also)
                        //core.db.executeNonQuery($"delete from ccfields where name='objectprogramid' and contentcontrolid={cp.Content.GetID("Content fields")}");
                        core.siteProperties.dataBuildVersion = "23.7.21.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "23.7.28.6")) {
                        //
                        // -- remove page edit tag
                        core.siteProperties.setProperty("allow page settings edit", false);
                        core.siteProperties.dataBuildVersion = "23.7.28.6";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "23.11.26.1")) {
                        //
                        // -- change sitewarnings field from text to varchar. If a row is too long, the next block converts it to varchar(max)
                        core.db.executeNonQuery("if not exists (select 1 from ccsitewarnings where datalength(description)>4000) ALTER TABLE ccsitewarnings ALTER COLUMN description VARCHAR(4000)");
                        //
                        // -- convert all text to varchar(nmax)
                        foreach (var table in DbBaseModel.createList<TableModel>(cp, "(active>0)and(name is not null)and(name<>'')")) {
                            DataTable dt = core.db.executeQuery($"SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = '{table.name}' and data_type='text'");
                            if (dt?.Rows == null && dt.Rows.Count == 0) { continue; }
                            foreach (DataRow dr in dt.Rows) {
                                core.db.executeNonQuery($"ALTER TABLE [{table.name}] ALTER COLUMN [{cp.Utils.EncodeText(dr[0])}] VARCHAR(max)");
                            }
                        }
                        core.siteProperties.dataBuildVersion = "23.11.26.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "24.1.1.1")) {
                        //
                        // -- old sites, turn off all password requirements
                        core.siteProperties.passwordBlockUsedPasswordPeriod = 0;
                        core.siteProperties.passwordMinLength = 0;
                        core.siteProperties.passwordRequiresLowercase = false;
                        core.siteProperties.passwordRequiresNumber = false;
                        core.siteProperties.passwordRequiresSpecialCharacter = false;
                        core.siteProperties.passwordRequiresUppercase = false;
                        core.siteProperties.clearAdminPasswordOnHash = false;
                        core.siteProperties.dataBuildVersion = "24.1.1.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "24.7.6.1")) {
                        //
                        // -- remove deprecated fields
                        cp.Db.ExecuteNonQuery("delete from ccfields where name='boaddedupuserid'");
                        core.siteProperties.dataBuildVersion = "24.7.6.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "24.7.31.1")) {
                        //
                        // -- deprecate wrappers
                        cp.Db.ExecuteNonQuery("delete from ccMenuEntries where ccguid='{131E0319-D516-4AB2-BBDA-D7EA63A8AD9E}'");
                        cp.Db.ExecuteNonQuery("update cccontent set isbasecontent=0 where name='Wrappers'");
                        // leave table and content metadata in case an addon accesses the data
                        //
                        // -- delete old hardcoded menu entries
                        cp.Db.ExecuteNonQuery("delete from ccMenuEntries where ccguid='{131E0319-D516-4AB2-BBDA-D7EA63A8AD9E}'");
                        cp.Db.ExecuteNonQuery("update cccontent set isbasecontent=0 where name='Wrappers'");
                        // leave table and content metadata in case an addon accesses the data
                        core.siteProperties.dataBuildVersion = "24.7.31.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "24.12.19.0")) {
                        //
                        // -- update redactor, needed because edit modal needs redactor js to load the redactor library
                        installCollectionFromLibrary(core, Constants.redactorCollectionGuid, "Redactor", logPrefix);
                        core.siteProperties.dataBuildVersion = "24.12.19.0";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "24.12.28.0")) {
                        //
                        // -- Sort Methods created without name caused duplicates
                        // -- merging will cause issues, but they have a blank name anyway
                        cp.Db.ExecuteNonQuery("delete from ccSortMethods where (name is null)or(name='')or(orderbyclause is null)or(orderbyclause='')");
                        BuildController.verifySortMethod(core, "By Name", "name");
                        BuildController.verifySortMethod(core, "By Alpha Sort Order Field", "sortorder");
                        BuildController.verifySortMethod(core, "By Date", "dateadded");
                        BuildController.verifySortMethod(core, "By Date Reverse", "dateadded desc");
                        BuildController.verifySortMethod(core, "By Alpha Sort Order Then Oldest First", "sortorder,id");
                        //
                        // -- staff and site manager groups have duplicates because xml installed records by guid after build created them programmatically
                        mergeGroupFixCase(cp, "Staff");
                        mergeGroupFixCase(cp, "Site Managers");
                        core.siteProperties.dataBuildVersion = "24.12.28.0";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "24.12.28.3")) {
                        //
                        // -- append breadcrumb widget to all pages with feature set
                        foreach (var page in DbBaseModel.createList<PageContentModel>(cp, "allowReturnLinkDisplay>0")) {
                            if (!tryGetAddonList(core, page, logPrefix, out List<AddonListItemModel> addonList)) { continue; }
                            if (addonList is null) { addonList = []; }
                            if (addonList.Count == 0 || addonList[0].designBlockTypeGuid != Constants.addonGuidBreadcrumbWidget) {
                                addonList.Insert(0, new AddonListItemModel {
                                    designBlockTypeGuid = Constants.addonGuidBreadcrumbWidget,
                                    designBlockTypeName = Constants.addonNameBreadcrumbWidget,
                                    instanceGuid = GenericController.getGUID(),
                                    renderedHtml = "",
                                    renderedAssets = new Models.AddonAssetsModel {
                                        headStyles = [],
                                        headStylesheetLinks = [],
                                        headJs = [],
                                        headJsLinks = [],
                                        bodyJs = [],
                                        bodyJsLinks = []
                                    },
                                    columns = [],
                                    settingsEditUrl = "",
                                    addonEditUrl = ""
                                });
                            }
                            page.allowReturnLinkDisplay = false;
                            page.addonList = cp.JSON.Serialize(addonList);
                            page.save(cp);
                        }

                        mergeGroupFixCase(cp, "Staff");
                        mergeGroupFixCase(cp, "Site Managers");
                        core.siteProperties.dataBuildVersion = "24.12.28.3";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "25.3.2.2")) {
                        //
                        // -- update breadcrumb widget in addonlist to populate null entries
                        foreach (var page in DbBaseModel.createList<PageContentModel>(cp)) {
                            bool updated = false;
                            if (!tryGetAddonList(core, page, logPrefix, out List<AddonListItemModel> addonList)) { continue; }
                            if (addonList is null) { continue; }
                            if (addonList.Count == 0) { continue; }
                            foreach (var addon in addonList) {
                                if (addon.designBlockTypeGuid == Constants.addonGuidBreadcrumbWidget) {
                                    if (addon.renderedAssets == null) {
                                        updated = true;
                                        addon.renderedAssets = new Models.AddonAssetsModel {
                                            headStyles = [],
                                            headStylesheetLinks = [],
                                            headJs = [],
                                            headJsLinks = [],
                                            bodyJs = [],
                                            bodyJsLinks = []
                                        };
                                        if (addon.columns == null) {
                                            updated = true;
                                            addon.columns = new List<Models.AddonListColumnItemModel>();
                                        }
                                    }
                                }
                            }
                            if (updated) {
                                page.addonList = cp.JSON.Serialize(addonList);
                                page.save(cp);
                            }
                        }
                        core.siteProperties.dataBuildVersion = "25.3.2.2";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "25.5.28.21")) {
                        //
                        // -- delete Editor Config Tool (dup of ConfigureEditClass)
                        core.db.executeNonQuery("delete from ccaggregatefunctions where ccguid='{C2100D71-8993-4491-8D75-79FCF6B329E9}'");
                        //
                        // -- delete Editor Config Tool (dup of ConfigureListClass)
                        core.db.executeNonQuery("delete from ccaggregatefunctions where ccguid='{91373E4C-4562-42DD-A121-C5E09DAF1CFE}'");
                        core.siteProperties.dataBuildVersion = "25.5.28.21";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "25.10.5.3")) {
                        //
                        // -- sprint-10, release edit modal beta
                        cp.Site.SetProperty("allow edit modal beta", true);
                        cp.Site.SetProperty("allow afw pagination beta", true);
                        core.siteProperties.dataBuildVersion = "25.10.5.3";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "26.4.18.1")) {
                        //
                        // -- site properties fieldvalue should be nvarchar(max)
                        var query = @$"
                            DECLARE @sql nvarchar(max) = '';
                            SELECT @sql += 'DROP INDEX ' + QUOTENAME(i.name) + ' ON ccSetup;' + CHAR(13)
                            FROM sys.indexes i
                            INNER JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                            INNER JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                            WHERE i.object_id = OBJECT_ID('ccSetup')
                                AND c.name = 'FieldValue'
                                AND i.type > 0
                                AND i.is_primary_key = 0
                                AND i.is_unique_constraint = 0;
                            EXEC sp_executesql @sql;";
                        core.db.executeNonQuery(query);
                        //
                        query = "ALTER TABLE ccSetup ALTER COLUMN FieldValue nvarchar(max) NULL;";
                        core.db.executeNonQuery(query);
                        core.siteProperties.dataBuildVersion = "26.4.18.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "26.4.19.1")) {
                        //
                        // -- delete deprecated Server Diagnostic addon, replaced by GetServerDiagnosticsSummary in StatusClass
                        core.db.executeNonQuery("delete from ccaggregatefunctions where ccguid='{58239C18-1B40-4401-9E6F-25E057327393}'");
                        core.siteProperties.dataBuildVersion = "26.4.19.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "26.4.30.1")) {
                        //
                        // -- rename helpfiles prefixed with "Base5." to "Contensive."
                        string helpFilesPath = "helpfiles\\";
                        foreach (var file in core.privateFiles.getFileList(helpFilesPath)) {
                            if (file.Name.StartsWith("Base5.", StringComparison.OrdinalIgnoreCase)) {
                                string newFilename = $"Contensive.{file.Name.Substring("Base5.".Length)}";
                                if (core.privateFiles.fileExists($"{helpFilesPath}{newFilename}")) {
                                    //
                                    // -- the base collection already installed the new file
                                    core.privateFiles.deleteFile($"{helpFilesPath}{file.Name}");
                                    continue;
                                }
                                core.privateFiles.renameFile($"{helpFilesPath}{file.Name}", newFilename);
                            }
                        }
                        core.siteProperties.dataBuildVersion = "26.4.30.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "26.7.8.1")) {
                        //
                        // -- one-time upgrade: reinstall common addon collections from the library
                        //    because the dotnet framework changed, these collections need to be updated
                        upgradeCommonCollectionsFromLibrary(core, cp, logPrefix);
                        core.siteProperties.dataBuildVersion = "26.7.8.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "26.8.10.1")) {
                        //
                        // -- upgrade altSizeList fields from Text to LongText for JSON format
                        try {
                            using var dt = core.db.executeQuery(
                                "SELECT f.id, f.name, c.name AS contentName, t.name AS tableName"
                                + " FROM ccfields f"
                                + " JOIN cccontent c ON c.id = f.contentid"
                                + " JOIN cctables t ON t.id = c.contenttableid"
                                + " WHERE f.name LIKE '%altsizelist%'"
                                + $" AND f.type = {(int)BaseClasses.CPContentBaseClass.FieldTypeIdEnum.Text}"
                            );
                            if (dt?.Rows != null) {
                                foreach (System.Data.DataRow dr in dt.Rows) {
                                    string fieldName = GenericController.getText(dr["name"]);
                                    string tableName = GenericController.getText(dr["tableName"]);
                                    int fieldId = GenericController.getInteger(dr["id"]);
                                    //
                                    // -- drop any indexes on this column before altering
                                    try {
                                        core.db.executeNonQuery(
                                            $"DECLARE @sql NVARCHAR(MAX) = '';"
                                            + $" SELECT @sql = @sql + 'DROP INDEX [' + i.name + '] ON [{tableName}]; '"
                                            + $" FROM sys.indexes i"
                                            + $" JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id"
                                            + $" JOIN sys.columns c ON ic.object_id = c.object_id AND ic.column_id = c.column_id"
                                            + $" WHERE c.name = '{fieldName}'"
                                            + $" AND i.object_id = OBJECT_ID('{tableName}')"
                                            + $" AND i.is_primary_key = 0;"
                                            + $" IF LEN(@sql) > 0 EXEC sp_executesql @sql;"
                                        );
                                    } catch (Exception) {
                                        // -- index drop may fail if no indexes exist, continue
                                    }
                                    //
                                    // -- alter the column to nvarchar(max)
                                    core.db.executeNonQuery($"ALTER TABLE [{tableName}] ALTER COLUMN [{fieldName}] NVARCHAR(MAX)");
                                    //
                                    // -- update field type from Text to LongText. Last, so a repeated step finds a field that failed
                                    core.db.executeNonQuery($"UPDATE ccfields SET type={(int)BaseClasses.CPContentBaseClass.FieldTypeIdEnum.LongText} WHERE id={fieldId}");
                                }
                            }
                        } catch (Exception ex) {
                            logger.Error(ex, $"{core.logCommonMessage},{logPrefix}, altSizeList field migration");
                            throw;
                        }
                        core.siteProperties.dataBuildVersion = "26.8.10.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "26.9.4.1")) {
                        //
                        // -- migrate AllowLinkLogin to AllowLinkRecognize
                        // -- if AllowLinkLogin was enabled, enable AllowLinkRecognize and disable AllowLinkLogin
                        // -- this preserves link tracking behavior while removing the security risk of automatic login
                        if (core.siteProperties.getBoolean("AllowLinkLogin", false)) {
                            core.siteProperties.setProperty("AllowLinkRecognize", "true");
                            core.siteProperties.setProperty("AllowLinkLogin", "false");
                        }
                        core.siteProperties.dataBuildVersion = "26.9.4.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "26.9.5.40517")) {
                        //
                        // -- one-time backfill of personTypeId for all existing people records.
                        //    New records are set by SessionController (Guest/Bot) and AuthController (Contact).
                        //    This migration classifies legacy records that predate the personTypeId field.
                        //
                        //    Order matters: bots first (join-based), then guests, then contacts.
                        //    Only touch records still at 0 (Unknown) so this is safe to re-run.
                        //
                        try {
                            //
                            // -- bots: createdByVisit=1 with a bot visitor record
                            core.db.executeNonQuery($"update ccmembers set personTypeId=1 from ccmembers u inner join ccvisitors v on v.MemberID=u.id where (u.personTypeId=0)and(u.createdbyvisit=1)and(v.bot=1)");
                            //
                            // -- bots: createdByVisit=1 with a bot visit record (catches visitors without a ccvisitors row)
                            core.db.executeNonQuery($"update ccmembers set personTypeId=1 from ccmembers u inner join ccvisits v on v.MemberID=u.id where (u.personTypeId=0)and(u.createdbyvisit=1)and(v.bot=1)");
                            //
                            // -- contacts: createdByVisit=1 but have an email address (real people who arrived via a visit)
                            core.db.executeNonQuery($"update ccmembers set personTypeId=3 where (personTypeId=0 or personTypeId is null)and(createdbyvisit=1)and(email is not null)and(email<>'')");
                            //
                            // -- guests: createdByVisit=1 and still unknown (not caught as bot or contact above)
                            core.db.executeNonQuery($"update ccmembers set personTypeId=2 where (personTypeId=0 or personTypeId is null)and(createdbyvisit=1)");
                            //
                            // -- contacts: createdByVisit=0 and still unknown (manually created or previously promoted)
                            core.db.executeNonQuery($"update ccmembers set personTypeId=3 where (personTypeId=0 or personTypeId is null)and(createdbyvisit=0)");
                        } catch (Exception ex) {
                            logger.Error(ex, $"{core.logCommonMessage},{logPrefix}, personTypeId backfill migration");
                            throw;
                        }
                        core.siteProperties.dataBuildVersion = "26.9.5.40517";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "26.9.21.2")) {
                        //
                        // -- update existing library file type extension lists and flags to current values.
                        //    verifyLibraryFileTypes only creates records that don't exist, so existing
                        //    databases need their extension lists and flags corrected here.
                        //
                        try {
                            updateLibraryFileTypeRecord(core, "Image", "GIF,JPG,JPE,JPEG,JFIF,BMP,PNG,SVG,WEBP,ICO", isImage: true, isVideo: false, isDownload: false);
                            updateLibraryFileTypeRecord(core, "Video", "ASX,AVI,WMV,MOV,MPG,MPEG,MP4,QT,RM,WEBM,MKV,M4V,FLV", isImage: false, isVideo: true, isDownload: false);
                            updateLibraryFileTypeRecord(core, "Audio", "AIF,AIFF,ASF,CDA,M4A,M4P,MP2,MP3,MPA,WAV,WMA", isImage: false, isVideo: false, isDownload: true);
                            updateLibraryFileTypeRecord(core, "Word", "DOC,DOCX", isImage: false, isVideo: false, isDownload: true);
                            updateLibraryFileTypeRecord(core, "PDF", "PDF", isImage: false, isVideo: false, isDownload: true);
                            updateLibraryFileTypeRecord(core, "Excel", "XLS,XLSX,CSV", isImage: false, isVideo: false, isDownload: true);
                            updateLibraryFileTypeRecord(core, "Power Point", "PPT,PPS,PPTX", isImage: false, isVideo: false, isDownload: true);
                        } catch (Exception ex) {
                            logger.Error(ex, $"{core.logCommonMessage},{logPrefix}, library file type extension list update");
                            throw;
                        }
                        //
                        // -- one-time backfill of fileTypeId on all library files.
                        //    Matches each file's extension against ccLibraryFileTypes.extensionList
                        //    to assign the correct fileTypeId. Files with no extension match get the Default type.
                        //
                        try {
                            var fileTypes = DbBaseModel.createList<LibraryFileTypeModel>(cp);
                            int defaultFileTypeId = 0;
                            foreach (var fileType in fileTypes) {
                                if (string.IsNullOrWhiteSpace(fileType.extensionList) && fileType.name.Equals("Default", StringComparison.InvariantCultureIgnoreCase)) {
                                    defaultFileTypeId = fileType.id;
                                }
                            }
                            //
                            // -- for each file type with extensions, update all library files whose extension matches
                            foreach (var fileType in fileTypes) {
                                if (string.IsNullOrWhiteSpace(fileType.extensionList)) { continue; }
                                string[] extensions = fileType.extensionList.Split(',').Select(e => e.Trim()).Where(e => !string.IsNullOrEmpty(e)).ToArray();
                                if (extensions.Length == 0) { continue; }
                                //
                                // -- build WHERE clause matching files ending with each extension
                                var whereParts = new List<string>();
                                foreach (string ext in extensions) {
                                    whereParts.Add($"filename LIKE '%.{ext}'");
                                }
                                string whereClause = string.Join(" OR ", whereParts);
                                core.db.executeNonQuery($"UPDATE cclibraryfiles SET fileTypeId={fileType.id} WHERE ({whereClause})");
                            }
                            //
                            // -- assign Default type to any files that still have no fileTypeId
                            if (defaultFileTypeId > 0) {
                                core.db.executeNonQuery($"UPDATE cclibraryfiles SET fileTypeId={defaultFileTypeId} WHERE (fileTypeId=0 OR fileTypeId IS NULL)");
                            }
                        } catch (Exception ex) {
                            logger.Error(ex, $"{core.logCommonMessage},{logPrefix}, library file fileTypeId backfill migration");
                            throw;
                        }
                        core.siteProperties.dataBuildVersion = "26.9.21.2";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "26.11.12.1")) {
                        //
                        // -- backfill activityType text field from legacy typeId integer
                        try {
                            core.db.executeNonQuery(
                                "UPDATE ccActivityLog"
                                + " SET activityType = CASE typeId"
                                + "   WHEN 1 THEN 'Online Visit'"
                                + "   WHEN 2 THEN 'Online Purchase'"
                                + "   WHEN 3 THEN 'Email To'"
                                + "   WHEN 4 THEN 'Email From'"
                                + "   WHEN 5 THEN 'Call To'"
                                + "   WHEN 6 THEN 'Call From'"
                                + "   WHEN 7 THEN 'Text To'"
                                + "   WHEN 8 THEN 'Text From'"
                                + "   WHEN 9 THEN 'Meeting Online'"
                                + "   WHEN 10 THEN 'Meeting In Person'"
                                + "   WHEN 11 THEN 'Contact Update'"
                                + "   WHEN 12 THEN 'Text Delivered'"
                                + "   WHEN 13 THEN 'Text Failed'"
                                + "   WHEN 14 THEN 'Text Link Clicked'"
                                + "   WHEN 15 THEN 'Text Opt Out'"
                                + "   WHEN 16 THEN 'Online Form Submit'"
                                + "   ELSE 'Online Visit'"
                                + " END"
                                + " WHERE (activityType IS NULL OR activityType = '')"
                                + " AND (typeId IS NOT NULL AND typeId > 0)"
                            );
                        } catch (Exception ex) {
                            logger.Error(ex, $"{core.logCommonMessage},{logPrefix}, activityType backfill migration");
                            throw;
                        }
                        core.siteProperties.dataBuildVersion = "26.11.12.1";
                    }
                    //
                    if (GenericController.versionIsOlder(DataBuildVersion, "26.11.26.1")) {
                        //
                        // -- persist cookiePrefix for apps that never had it set in config.json
                        if (string.IsNullOrEmpty(core.appConfig.cookiePrefix)) {
                            core.appConfig.cookiePrefix = core.appConfig.name;
                            core.appConfig.save(core);
                        }
                        core.siteProperties.dataBuildVersion = "26.11.26.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "26.11.26.2")) {
                        //
                        // -- ensure robots.txt contains a Disallow rule for method= URLs
                        //    to prevent bots from indexing authentication pages
                        try {
                            string robotsTxt = core.siteProperties.robotsTxt;
                            if (!string.IsNullOrEmpty(robotsTxt)) {
                                bool hasMethodDisallow = false;
                                foreach (string line in robotsTxt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
                                    string trimmed = line.Trim();
                                    if (trimmed.StartsWith("Disallow:", StringComparison.OrdinalIgnoreCase)) {
                                        string path = trimmed.Substring("Disallow:".Length).Trim();
                                        if (path.IndexOf("method=", StringComparison.OrdinalIgnoreCase) >= 0) {
                                            hasMethodDisallow = true;
                                            break;
                                        }
                                    }
                                }
                                if (!hasMethodDisallow) {
                                    robotsTxt += "\r\nDisallow: /*?*method=";
                                    core.privateFiles.saveFile(core.siteProperties.robotsTxtFilename, robotsTxt);
                                }
                            }
                        } catch (Exception ex) {
                            logger.Error(ex, $"{core.logCommonMessage},{logPrefix}, robots.txt method= disallow migration");
                            throw;
                        }
                        core.siteProperties.dataBuildVersion = "26.11.26.2";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "26.12.9.1")) {
                        //
                        // -- delete deprecated Manual Query Tool addon (security risk: allows arbitrary SQL execution)
                        core.db.executeNonQuery("delete from ccaggregatefunctions where ccguid='{06599137-B3F5-41E7-8D44-FC281D20DEEC}'");
                        core.siteProperties.dataBuildVersion = "26.12.9.1";
                    }
                    if (GenericController.versionIsOlder(DataBuildVersion, "26.12.31.18100")) {
                        //
                        // -- clear the secrets in page views saved before LogRedactionPolicy was applied to them
                        clearViewingSecrets(core, logPrefix);
                        core.siteProperties.dataBuildVersion = "26.12.31.18100";
                    }
                    //
                    // -- Reload
                    core.cache.invalidateAll();
                    core.cacheRuntime.clear();
                }
                //
                // -- text message block list file migration. Gated on its own flag, not the build version, so no other build can skip it
                migrateTextMessageBlockListOnce(core, logPrefix);
                return true;
            } catch (Exception ex) {
                errorMessage = $"DATA MIGRATION STOPPED. The database is at version [{core.siteProperties.dataBuildVersion}], the step after it failed. Fix the cause and run the upgrade again, it continues with that step. {ex.GetBaseException().Message}";
                logger.Error(ex, $"{core.logCommonMessage},{logPrefix}, {errorMessage}");
                return false;
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Clear the secrets saved with older page views (ccviewings). The posted form is cleared in every row, the query string
        /// and the referer only where they hold a secret, because reports use them. Same rules as LogRedactionPolicy.
        /// Safe to repeat. Throws if it fails.
        /// </summary>
        /// <param name="core"></param>
        /// <param name="logPrefix"></param>
        private static void clearViewingSecrets(CoreController core, string logPrefix) {
            long firstId;
            long lastId;
            using (DataTable dt = core.db.executeQuery("select isnull(min(id),0) as firstId, isnull(max(id),0) as lastId from ccviewings")) {
                firstId = Convert.ToInt64(dt.Rows[0]["firstId"]);
                lastId = Convert.ToInt64(dt.Rows[0]["lastId"]);
            }
            //
            // -- small steps, so a site in use can keep saving page views to this table
            const int idsPerStep = 2000;
            int rowsCleared = 0;
            for (long id = firstId; id <= lastId; id += idsPerStep) {
                int stepRows = 0;
                core.db.executeNonQuery("update ccviewings set form=null,"
                    + $" querystring=case when {getHasSecretCriteria("querystring")} then null else querystring end,"
                    + $" referer=case when {getHasSecretCriteria("referer")} then null else referer end"
                    + $" where id>={id} and id<{id + idsPerStep}"
                    + $" and (form is not null or {getHasSecretCriteria("querystring")} or {getHasSecretCriteria("referer")})", ref stepRows);
                rowsCleared += stepRows;
            }
            logger.Info($"{core.logCommonMessage},{logPrefix}, page view secrets cleared, rows [{rowsCleared}]");
        }
        //
        /// <summary>
        /// sql criteria, true if a url or query string field holds a password, token or eid. eid is a whole name, pageid= and siteid= also end in eid=
        /// </summary>
        private static string getHasSecretCriteria(string fieldName)
            => $"({fieldName} like '%password=%' or {fieldName} like '%token=%' or {fieldName} like '%tokenkey=%' or {fieldName} like 'eid=%' or {fieldName} like '%[^a-z0-9_]eid=%')";
        //
        // ====================================================================================================
        /// <summary>
        /// the legacy private file that held the text message block list. Lines are [new-line][digits][tab][date]
        /// </summary>
        public const string legacyTextMessageBlockListPathFilename = "Config\\TextMessageBlockList.txt";
        //
        // ====================================================================================================
        /// <summary>
        /// Move the content of the legacy text message block list file into the Text Message Block List table. Idempotent.
        /// Each line is split on tab. Part 0 is the phone (converted to E.164 with the site's default country code, skipped if invalid), part 1 is the date (default now).
        /// </summary>
        /// <param name="core"></param>
        /// <param name="fileContent">The text of the legacy file. Blank returns 0.</param>
        /// <returns>The number of rows added to the table</returns>
        public static int migrateTextMessageBlockList(CoreController core, string fileContent)
            => migrateTextMessageBlockList(core, fileContent, out _);
        //
        // ====================================================================================================
        /// <summary>
        /// Move the content of the legacy text message block list file into the Text Message Block List table. Idempotent. See the overload without failedLines.
        /// </summary>
        /// <param name="core"></param>
        /// <param name="fileContent">The text of the legacy file. Blank returns 0.</param>
        /// <param name="failedLines">The number of lines that threw an error (invalid phone numbers are skipped, not failed)</param>
        /// <returns>The number of rows added to the table</returns>
        public static int migrateTextMessageBlockList(CoreController core, string fileContent, out int failedLines) {
            int added = 0;
            failedLines = 0;
            if (string.IsNullOrWhiteSpace(fileContent)) { return 0; }
            int lineIndex = 0;
            string defaultCountryCode = core.cpParent.Site.GetText(Constants.sitePropertySmsDefaultCountryCode, "1");
            foreach (string rawLine in fileContent.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
                lineIndex++;
                try {
                    string[] parts = rawLine.Split('\t');
                    string e164 = SmsPhoneController.toE164(parts[0], defaultCountryCode);
                    if (string.IsNullOrEmpty(e164)) { continue; }
                    DateTime dateBlocked = DateTime.Now;
                    if (parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1])) {
                        if (!DateTime.TryParse(parts[1].Trim(), CultureInfo.CurrentCulture, DateTimeStyles.None, out dateBlocked)) {
                            dateBlocked = DateTime.Now;
                        }
                    }
                    if (TextMessageBlockListModel.add(core.cpParent, e164, (int)TextMessageBlockListModel.BlockSourceEnum.Migrated, 0, "migrated from private file", dateBlocked)) {
                        added++;
                    }
                } catch (Exception ex) {
                    //
                    // -- one bad line does not stop the migration
                    failedLines++;
                    logger.Error(ex, $"{core.logCommonMessage}, text message block list migration, line [{lineIndex}]");
                }
            }
            return added;
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Run the block list file migration once per site. Runs on every upgrade until it succeeds (the file was read and no line failed), then sets the site property
        /// SMS Block List Migrated. Idempotent, so a partial run is safely repeated. The file is left in place and is no longer read.
        /// </summary>
        /// <param name="core"></param>
        /// <param name="logPrefix"></param>
        /// <returns>true if the migration has completed (now or before)</returns>
        public static bool migrateTextMessageBlockListOnce(CoreController core, string logPrefix) {
            try {
                if (core.siteProperties.getBoolean(Constants.sitePropertySmsBlockListMigrated, false)) { return true; }
                string legacyBlockListFile = core.privateFiles.readFileText(legacyTextMessageBlockListPathFilename);
                if (string.IsNullOrWhiteSpace(legacyBlockListFile)) {
                    //
                    // -- empty read: no file, an empty list, or a read that silently returned nothing (remote 404 edge cases, another server's local file).
                    // -- Do not set the flag, so a later upgrade can still migrate a file that becomes readable. Costs one file read per upgrade.
                    logger.Info($"{core.logCommonMessage},{logPrefix}, text message block list migration, legacy file empty or not found, will check again on the next upgrade");
                    return false;
                }
                int added = migrateTextMessageBlockList(core, legacyBlockListFile, out int failedLines);
                if (failedLines > 0) {
                    logger.Error($"{core.logCommonMessage},{logPrefix}, text message block list migration, [{added}] numbers added, [{failedLines}] lines failed. It will run again on the next upgrade.");
                    return false;
                }
                core.siteProperties.setProperty(Constants.sitePropertySmsBlockListMigrated, true);
                logger.Info($"{core.logCommonMessage},{logPrefix}, text message block list migration complete, [{added}] numbers added");
                return true;
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage},{logPrefix}, text message block list migration failed. It will run again on the next upgrade.");
                return false;
            }
        }
        //
        // ====================================================================================================
        /// <summary>
        /// Update an existing library file type record's extension list and flags.
        /// </summary>
        private static void updateLibraryFileTypeRecord(CoreController core, string name, string extensionList, bool isImage, bool isVideo, bool isDownload) {
            core.db.executeNonQuery(
                $"UPDATE ccLibraryFileTypes SET extensionList={DbController.encodeSQLText(extensionList)}"
                + $",isImage={(isImage ? 1 : 0)}"
                + $",isVideo={(isVideo ? 1 : 0)}"
                + $",isDownload={(isDownload ? 1 : 0)}"
                + $" WHERE name={DbController.encodeSQLText(name)}"
            );
        }
        //
        // ====================================================================================================
        //
        private static void mergeGroupFixCase(CPClass cp, string groupName) {
            List<GroupModel> groups = DbBaseModel.createList<GroupModel>(cp, $"name='{groupName}'");
            foreach (GroupModel group in groups.Skip(1)) {
                using (DataTable dt = cp.Db.ExecuteQuery("select t.name from ccfields f left join cccontent c on c.id=f.ContentID left join cctables t on t.id=c.ContentTableID where f.name='groupid'")) {
                    if (dt?.Rows != null) {
                        foreach (DataRow row in dt.Rows) {
                            string tableName = cp.Utils.EncodeText(row["name"]);
                            if (string.IsNullOrWhiteSpace(tableName) || !cp.Db.IsTable(tableName)) { continue; }
                            cp.Db.ExecuteNonQuery($"update [{tableName}] set groupid={groups.First().id} where groupId={group.id}");
                        }
                    }
                    cp.Db.Delete("ccgroups", group.id);
                }
                cp.Db.ExecuteNonQuery($"update ccgroups set name={cp.Db.EncodeSQLText(groupName)} where name={cp.Db.EncodeSQLText(groupName)}");
            };
        }
        //
        // ====================================================================================================
        //
        /// <summary>
        /// Read a page's addonList. False if it is not valid json. The page is logged and left as it is, so it does not stop the upgrade.
        /// </summary>
        private static bool tryGetAddonList(CoreController core, PageContentModel page, string logPrefix, out List<AddonListItemModel> addonList) {
            try {
                addonList = core.cpParent.JSON.Deserialize<List<AddonListItemModel>>(page.addonList);
                return true;
            } catch (Exception ex) {
                addonList = null;
                logger.Warn(ex, $"{core.logCommonMessage},{logPrefix}, page [{page.id}] skipped, its addonList is not valid");
                return false;
            }
        }
        //
        // ====================================================================================================
        //
        public static void convertPageContentToAddonList(CoreController core, PageContentModel page) {
            // 
            // -- save copyFilename copy to new Text Block record
            string textBlockInstanceGuid = GenericController.getGUID();
            string sqlTextBlock = "insert into dbText (active,name,text,ccguid) values (1,'Text Block'," + core.cpParent.Db.EncodeSQLText(page.copyfilename.content) + "," + core.cpParent.Db.EncodeSQLText(textBlockInstanceGuid) + ")";
            // 
            // -- assign all child pages without a childpageListname to this new childpageList addon
            string childListInstanceGuid = GenericController.getGUID();
            string sqlChildPages = "update ccpagecontent set parentListName=" + core.cpParent.Db.EncodeSQLText(childListInstanceGuid) + " where (parentId=" + page.id + ")and((parentListName='')or(parentListName is null))";
            //
            // -- set defaultAddonList.json into page.addonList
            string addonList = Resources.defaultAddonListJson.replace("{textBlockInstanceGuid}", textBlockInstanceGuid, StringComparison.InvariantCulture).replace("{childListInstanceGuid}", childListInstanceGuid, StringComparison.InvariantCulture);
            string sqlPage = "update ccpagecontent set addonList=" + core.cpParent.Db.EncodeSQLText(addonList) + " where (id=" + page.id + ")";
            //
            // -- all or nothing, a repeated step converts the pages without an addonList again
            core.cpParent.Db.ExecuteNonQuery($"set xact_abort on; begin transaction; {sqlTextBlock}; {sqlChildPages}; {sqlPage}; commit transaction;");
        }
        //
        //====================================================================================================
        /// <summary>
        /// Install a collection from the library for a migration step. Throws if the install fails, so the step fails.
        /// A collection the library does not offer to this site or version is logged and skipped, or the step could never pass.
        /// </summary>
        private static void installCollectionFromLibrary(CoreController core, string collectionGuid, string collectionName, string logPrefix) {
            ErrorReturnModel installError = new();
            var nonCriticalErrorList = new List<string>();
            var collectionsInstalledList = new List<string>();
            bool installed = CollectionLibraryController.installCollectionFromLibrary(core, false, new Stack<string>(), collectionGuid, ref installError, false, true, ref nonCriticalErrorList, logPrefix, ref collectionsInstalledList, false);
            string failure = getInstallFailure(installed, installError, collectionName);
            if (!string.IsNullOrEmpty(failure)) { throw new Exception(failure); }
            if (installError.hasErrorsOrWarnings) { logger.Warn($"{core.logCommonMessage},{logPrefix}, collection [{collectionName}], the upgrade continues. {installError}"); }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Why a collection install must fail its migration step, empty if the step can pass. Errors alone do not fail it. The installer
        /// also adds them when it skips a not-updateable collection or one data record, and those would fail again on every upgrade.
        /// </summary>
        /// <param name="downloaded">what installCollectionFromLibrary returned, false if the collection was not downloaded</param>
        /// <param name="installError"></param>
        /// <param name="collectionName"></param>
        public static string getInstallFailure(bool downloaded, ErrorReturnModel installError, string collectionName) {
            if (installError.installFailed) { return $"Error installing collection [{collectionName}]. {string.Join(" ", installError.errors)}"; }
            if (installError.downloadFailed) { return $"Collection [{collectionName}], or one it depends on, could not be downloaded from the library. {string.Join(" ", installError.errors.Concat(installError.warnings))}".Trim(); }
            if (!downloaded && installError.warnings.Count == 0) { return $"Collection [{collectionName}] could not be downloaded from the library. {string.Join(" ", installError.errors)}".Trim(); }
            return "";
        }
        //
        //====================================================================================================
        /// <summary>
        /// One-time upgrade: for each common addon collection, check if it is installed on the site.
        /// If installed, reinstall it from the addon collection library so the site gets the version
        /// built for the current dotnet framework. All are tried, then it throws if any failed.
        /// </summary>
        private static void upgradeCommonCollectionsFromLibrary(CoreController core, CPClass cp, string logPrefix) {
            string[] collectionNames = [
                "Personalization",
                "Contact Manager",
                "Resource Library",
                "Import Wizard",
                "Redactor Html Editor",
                "Ecommerce",
                "Membership Manager",
                "Meeting Manager",
                "Help Center"
            ];
            //
            // -- fetch the collection library list once
            var libraryList = CollectionLibraryModel.getCollectionLibraryList(core);
            if (libraryList == null) {
                throw new Exception("The collection library server did not respond.");
            }
            //
            // -- build a case-insensitive lookup from library name to guid
            var libraryGuidLookup = new Dictionary<string, string>(StringComparer.InvariantCultureIgnoreCase);
            foreach (var libCollection in libraryList) {
                if (!string.IsNullOrWhiteSpace(libCollection.name) && !string.IsNullOrWhiteSpace(libCollection.guid)) {
                    if (!libraryGuidLookup.ContainsKey(libCollection.name)) {
                        libraryGuidLookup[libCollection.name] = libCollection.guid;
                    }
                }
            }
            //
            // -- for each collection name, check if installed and reinstall from library
            var failedCollections = new List<string>();
            foreach (string collectionName in collectionNames) {
                try {
                    var installed = DbBaseModel.createByUniqueName<AddonCollectionModel>(cp, collectionName);
                    if (installed == null) { continue; }
                    //
                    // -- collection is installed, find its guid from the library
                    if (!libraryGuidLookup.TryGetValue(collectionName, out string collectionGuid)) {
                        logger.Warn($"{core.logCommonMessage},{logPrefix}, upgradeCommonCollectionsFromLibrary, collection [{collectionName}] installed but not found in library, skipping");
                        continue;
                    }
                    //
                    logger.Info($"{core.logCommonMessage},{logPrefix}, upgradeCommonCollectionsFromLibrary, reinstalling [{collectionName}] guid [{collectionGuid}]");
                    installCollectionFromLibrary(core, collectionGuid, collectionName, logPrefix);
                } catch (Exception ex) {
                    logger.Warn(ex, $"{core.logCommonMessage},{logPrefix}, upgradeCommonCollectionsFromLibrary, exception reinstalling [{collectionName}]");
                    failedCollections.Add($"{collectionName} ({ex.Message})");
                }
            }
            if (failedCollections.Count > 0) { throw new Exception($"Error reinstalling collections from the library: {string.Join(", ", failedCollections)}."); }
        }
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        //
        //====================================================================================================
        #region  IDisposable Support 
        //
        // this class must implement System.IDisposable
        // never throw an exception in dispose
        // Do not change or add Overridable to these methods.
        // Put cleanup code in Dispose(ByVal disposing As Boolean).
        //====================================================================================================
        //
        protected bool disposed;
        //
        public void Dispose() {
            // do not add code here. Use the Dispose(disposing) overload
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        //
        ~BuildDataMigrationController() {
            // do not add code here. Use the Dispose(disposing) overload
            Dispose(false);


        }
        //
        //====================================================================================================
        /// <summary>
        /// dispose.
        /// </summary>
        /// <param name="disposing"></param>
        protected virtual void Dispose(bool disposing) {
            if (!disposed) {
                disposed = true;
                if (disposing) {
                }
                //
                // cleanup non-managed objects
                //
            }
        }
        #endregion
    }
    //
}