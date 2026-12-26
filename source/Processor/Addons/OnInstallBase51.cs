using System;
using Contensive.Models.Db;
using Contensive.Processor.Controllers;
using static Contensive.Processor.Constants;
//
namespace Contensive.Processor.Addons.Base {
    //
    public class OnInstallClass : Contensive.BaseClasses.AddonBaseClass {
        //
        //====================================================================================================
        /// <summary>
        /// install all base51 collection addons
        /// </summary>
        /// <param name="cp"></param>
        /// <returns></returns>
        public override object Execute(Contensive.BaseClasses.CPBaseClass cp) {
            try {
                var core = ((CPClass)(cp)).core;
                //
                // -- admin site layouts
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutAdminSiteGuid, layoutAdminSiteName, layoutAdminSiteCdnPathFilename, layoutAdminSiteCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutAdminSidebarGuid, layoutAdminSidebarName, layoutAdminSidebarCdnPathFilename, layoutAdminSidebarCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLinkAliasPreviewEditorGuid, layoutLinkAliasPreviewEditorName, layoutLinkAliasPreviewEditorCdnPathFilename, layoutLinkAliasPreviewEditorCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutAdminEditIconGuid, layoutAdminEditIconName, layoutAdminEditIconCdnPathFilename, layoutAdminEditIconCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutEditAddModalGuid, layoutEditAddModalName, layoutEditAddModalCdnPathFilename, layoutEditAddModalCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutEditControlAutocompleteGuid, layoutEditControlAutocompleteName, layoutEditControlAutocompleteCdnPathFilename, layoutEditControlAutocompleteCdnPathFilename);
                //
                // -- admin UI layouts
                _ = LayoutController.updateLayout(core.cpParent, 0, guidLayoutPageWithNav, nameLayoutPageWithNav, pathFilenameLayoutAdminUIPageWithNav, pathFilenameLayoutAdminUIPageWithNav);
                _ = LayoutController.updateLayout(core.cpParent, 0, guidLayoutAdminUITwoColumnLeft, nameLayoutAdminUITwoColumnLeft, cdnPathFilenameLayoutAdminUITwoColumnLeft, cdnPathFilenameLayoutAdminUITwoColumnLeft);
                _ = LayoutController.updateLayout(core.cpParent, 0, guidLayoutAdminUITwoColumnRight, layoutAdminUITwoColumnRightName, layoutAdminUITwoColumnRightCdnPathFilename, layoutAdminUITwoColumnRightCdnPathFilename);
                //
                // -- layout builder layouts
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutAdminUILayoutBuilderBaseGuid, layoutAdminUILayoutBuilderBaseName, layoutAdminUILayoutBuilderBaseCdnPathFilename, layoutAdminUILayoutBuilderBaseCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutAdminUILayoutBuilderListBodyGuid, layoutAdminUILayoutBuilderListBodyName, layoutAdminUILayoutBuilderListBodyCdnPathFilename, layoutAdminUILayoutBuilderListBodyCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutAdminUILayoutBuilderNameValueBodyGuid, layoutAdminUILayoutBuilderNameValueBodyName, layoutAdminUILayoutBuilderNameValueBodyCdnPathFilename, layoutAdminUILayoutBuilderNameValueBodyCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutAdminUILayoutBuilderTabbedBodyGuid, layoutAdminUILayoutBuilderTabbedBodyName, layoutAdminUILayoutBuilderTabbedBodyCdnPathFilename, layoutAdminUILayoutBuilderTabbedBodyCdnPathFilename);
                //
                // -- blocking and verification layouts
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutEmailVerificationGuid, layoutEmailVerificationName, layoutEmailVerificationCdnPathFilename, layoutEmailVerificationCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutCustomBlockingRegistrationGuid, layoutCustomBlockingRegistrationName, layoutCustomBlockingRegistrationCdnPathFilename, layoutCustomBlockingRegistrationCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, SiteWarningMessageWrapperLayoutGuid, SiteWarningMessageWrapperLayoutName, SiteWarningMessageWrapperLayoutCdnPathFilename, SiteWarningMessageWrapperLayoutCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutCustomBlockingAgeRestrictionGuid, layoutCustomBlockingAgeRestrictionName, layoutCustomBlockingAgeRestrictionCdnPathFilename, layoutCustomBlockingAgeRestrictionCdnPathFilename);
                //
                // -- widget dashboard layouts
                _ = LayoutController.updateLayout(core.cpParent, 0, dashboardLayoutGuid, dashboardLayoutName, dashboardLayoutPathFilename, dashboardLayoutPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, dashboardWidgetNumberLayoutGuid, dashboardWidgetNumberLayoutName, dashboardWidgetNumberLayoutPathFilename, dashboardWidgetNumberLayoutPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, dashboardWidgetHtmlContentLayoutGuid, dashboardWidgetHtmlContentLayoutName, dashboardWidgetHtmlContentLayoutPathFilename, dashboardWidgetHtmlContentLayoutPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, dashboardWidgetPieChartLayoutGuid, dashboardWidgetPieChartLayoutName, dashboardWidgetPieChartLayoutPathFilename, dashboardWidgetPieChartLayoutPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, dashboardWidgetBarChartLayoutGuid, dashboardWidgetBarChartLayoutName, dashboardWidgetBarChartLayoutPathFilename, dashboardWidgetBarChartLayoutPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, dashboardWidgetLineChartLayoutGuid, dashboardWidgetLineChartLayoutName, dashboardWidgetLineChartLayoutPathFilename, dashboardWidgetLineChartLayoutPathFilename);
                //
                // -- password recovery layout
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutRecoverPasswordGuid, layoutRecoverPasswordName, layoutRecoverPasswordCdnPathFilename, layoutRecoverPasswordCdnPathFilename);
                //
                // -- login layouts
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLoginEmailNoPasswordAutoGuid, layoutLoginEmailNoPasswordAutoName, layoutLoginEmailNoPasswordAutoCdnPathFilename, layoutLoginEmailNoPasswordAutoCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLoginEmailNoPasswordGuid, layoutLoginEmailNoPasswordName, layoutLoginEmailNoPasswordCdnPathFilename, layoutLoginEmailNoPasswordCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLoginEmailPasswordAutoGuid, layoutLoginEmailPasswordAutoName, layoutLoginEmailPasswordAutoCdnPathFilename, layoutLoginEmailPasswordAutoCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLoginEmailPasswordGuid, layoutLoginEmailPasswordName, layoutLoginEmailPasswordCdnPathFilename, layoutLoginEmailPasswordCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLoginUsernameNoPasswordAutoGuid, layoutLoginUsernameNoPasswordAutoName, layoutLoginUsernameNoPasswordAutoCdnPathFilename, layoutLoginUsernameNoPasswordAutoCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLoginUsernameNoPasswordGuid, layoutLoginUsernameNoPasswordName, layoutLoginUsernameNoPasswordCdnPathFilename, layoutLoginUsernameNoPasswordCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLoginUsernamePasswordAutoGuid, layoutLoginUsernamePasswordAutoName, layoutLoginUsernamePasswordAutoCdnPathFilename, layoutLoginUsernamePasswordAutoCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLoginUsernamePasswordGuid, layoutLoginUsernamePasswordName, layoutLoginUsernamePasswordCdnPathFilename, layoutLoginUsernamePasswordCdnPathFilename);
                //
                // -- OTP login layouts
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLoginOtpEmailGuid, layoutLoginOtpEmailName, layoutLoginOtpEmailCdnPathFilename, layoutLoginOtpEmailCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLoginOtpCodeGuid, layoutLoginOtpCodeName, layoutLoginOtpCodeCdnPathFilename, layoutLoginOtpCodeCdnPathFilename);
                //
                // -- login by email layouts
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLoginByEmailGuid, layoutLoginByEmailName, layoutLoginByEmailCdnPathFilename, layoutLoginByEmailCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLoginByEmailOtpGuid, layoutLoginByEmailOtpName, layoutLoginByEmailOtpCdnPathFilename, layoutLoginByEmailOtpCdnPathFilename);
                _ = LayoutController.updateLayout(core.cpParent, 0, layoutLoginByEmailNewUserOtpGuid, layoutLoginByEmailNewUserOtpName, layoutLoginByEmailNewUserOtpCdnPathFilename, layoutLoginByEmailNewUserOtpCdnPathFilename);
                //
                // -- delete social media open graph addon
                //cp.Db.ExecuteNonQuery("delete from ccaggregatefunctions where ccguid='{13231CF9-C06D-4748-83F4-A49545C1B4DA}'");
                cp.Db.ExecuteNonQuery("delete from ccaggregatefunctions where ccguid='{DCBE4BD3-AF3C-4412-90E6-1740C391CE8E}'");
                cp.Db.ExecuteNonQuery("delete from ccaggregatefunctions where ccguid='{C8304551-7A85-400E-8DAC-DB3832A603DE}'");
                //
                // -- dashboard selection is now per-user via "Admin Nav Icon Dashboard" user property (default false = widget dashboard)
                //
                // -- delete duplicate "Design Block Themes" CDef left from the old base collection GUID.
                // The correct GUID is {8DB9D46E-2242-4A14-99FD-41B3FB3FFB5F} (from the Design Blocks collection).
                // The old GUID {96F6273C-F61D-4D55-898F-5F3BF6148A7F} created a duplicate metadata entry.
                cp.Db.ExecuteNonQuery("delete from ccContent where ccguid='{96F6273C-F61D-4D55-898F-5F3BF6148A7F}'");
                //
                // -- rename collection-defined indexes from old names to IX_cdef_ prefix
                //    so they are protected from auto-delete by SqlMaintenanceClass
                renameIndexIfExists(cp, "ccContent", "ccContentContentTableID", "IX_cdef_ccContentContentTableID");
                renameIndexIfExists(cp, "ccGroupRules", "ccGroupRulesGroupID", "IX_cdef_ccGroupRulesGroupID");
                renameIndexIfExists(cp, "ccGroupRules", "ccGroupRulesContentID", "IX_cdef_ccGroupRulesContentID");
                renameIndexIfExists(cp, "ccMembers", "ccMembersUsernameName", "IX_cdef_ccMembersUsernameName");
                renameIndexIfExists(cp, "ccMembers", "ccMembersLanguageID", "IX_cdef_ccMembersLanguageID");
                renameIndexIfExists(cp, "ccMembers", "ccMembersOrganizationID", "IX_cdef_ccMembersOrganizationID");
                renameIndexIfExists(cp, "ccMemberRules", "ccMemberRulesGroupID", "IX_cdef_ccMemberRulesGroupID");
                renameIndexIfExists(cp, "ccMemberRules", "ccMemberRulesMemberID", "IX_cdef_ccMemberRulesMemberID");
                renameIndexIfExists(cp, "ccMemberRules", "ccMemberRulesDateExpires", "IX_cdef_ccMemberRulesDateExpires");
                renameIndexIfExists(cp, "ccTopicRules", "ccTopicRulesTopicID", "IX_cdef_ccTopicRulesTopicID");
                renameIndexIfExists(cp, "ccTopicRules", "ccTopicRulesContentRecordKey", "IX_cdef_ccTopicRulesContentRecordKey");
                renameIndexIfExists(cp, "ccVisits", "ccVisitsVisitorID", "IX_cdef_ccVisitsVisitorID");
                renameIndexIfExists(cp, "ccVisits", "ccVisitsStartTime", "IX_cdef_ccVisitsStartTime");
                renameIndexIfExists(cp, "ccVisits", "ccVisitsREMOTE_ADDR", "IX_cdef_ccVisitsREMOTE_ADDR");
                renameIndexIfExists(cp, "ccVisits", "ccVisitsLastVisitTime", "IX_cdef_ccVisitsLastVisitTime");
                renameIndexIfExists(cp, "ccVisits", "ccVisitsStartDateValue", "IX_cdef_ccVisitsStartDateValue");
                renameIndexIfExists(cp, "ccVisits", "ccVisitsBrowser", "IX_cdef_ccVisitsBrowser");
                renameIndexIfExists(cp, "ccVisits", "ccVisitsMemberID", "IX_cdef_ccVisitsMemberID");
                renameIndexIfExists(cp, "ccViewings", "ccViewingsVisitID", "IX_cdef_ccViewingsVisitID");
                renameIndexIfExists(cp, "ccViewings", "ccViewingsRecordId", "IX_cdef_ccViewingsRecordId");
                renameIndexIfExists(cp, "ccViewings", "ccViewingsExcludeFromAnalytics", "IX_cdef_ccViewingsExcludeFromAnalytics");
                renameIndexIfExists(cp, "ccEmailLog", "ccEmailLogMemberID", "IX_cdef_ccEmailLogMemberID");
                renameIndexIfExists(cp, "ccMembers", "ccMembersAllowBulkEmail", "IX_cdef_ccMembersAllowBulkEmail");
                renameIndexIfExists(cp, "ccGroups", "ccGroupsAllowBulkEmail", "IX_cdef_ccGroupsAllowBulkEmail");
                renameIndexIfExists(cp, "ccEmail", "ccEmailConditionExpireDate", "IX_cdef_ccEmailConditionExpireDate");
                renameIndexIfExists(cp, "ccEmail", "ccEmailScheduleDate", "IX_cdef_ccEmailScheduleDate");
                renameIndexIfExists(cp, "ccEmail", "ccEmailSubmitted", "IX_cdef_ccEmailSubmitted");
                renameIndexIfExists(cp, "ccVisitSummary", "ccVisitSummaryDateTimeDuration", "IX_cdef_ccVisitSummaryDateTimeDuration");
                renameIndexIfExists(cp, "ccProperties", "ccPropertiesTypeidKeyIdActive", "IX_cdef_ccPropertiesTypeidKeyIdActive");
                renameIndexIfExists(cp, "ccFieldHelp", "ccFieldHelpFieldIdAcive", "IX_cdef_ccFieldHelpFieldIdAcive");
                renameIndexIfExists(cp, "ccTextMessageLog", "ccTextMessageLogProviderMessageId", "IX_cdef_ccTextMessageLogProviderMessageId");
                renameIndexIfExists(cp, "ccTextMessageLog", "ccTextMessageLogToPhone", "IX_cdef_ccTextMessageLogToPhone");
                renameIndexIfExists(cp, "ccTextMessageLog", "ccTextMessageLogFromPhone", "IX_cdef_ccTextMessageLogFromPhone");
                renameIndexIfExists(cp, "ccTextMessageBlockList", "ccTextMessageBlockListPhone", "IX_cdef_ccTextMessageBlockListPhone");
                renameIndexIfExists(cp, "ccTextMessageLinks", "ccTextMessageLinksToken", "IX_cdef_ccTextMessageLinksToken");
                renameIndexIfExists(cp, "ccvisitors", "ccVisitorsFingerprint", "IX_cdef_ccVisitorsFingerprint");
                //
                // -- backfill visitor.lastVisitTime for existing records
                //    step 1: set to dateAdded as a baseline for all visitors without a lastVisitTime
                cp.Db.ExecuteNonQuery("IF COL_LENGTH('ccvisitors','lastVisitTime') IS NOT NULL EXEC('update ccvisitors set lastVisitTime=dateAdded where lastVisitTime is null')");
                //    step 2: improve with the member's lastVisit date where it is more recent
                cp.Db.ExecuteNonQuery("IF COL_LENGTH('ccvisitors','lastVisitTime') IS NOT NULL EXEC('update ccvisitors set lastVisitTime=m.lastVisit from ccvisitors r inner join ccmembers m on m.id=r.memberId where m.lastVisit is not null and m.lastVisit>r.lastVisitTime')");
                //
                return "ok";
            } catch (Exception ex) {
                cp.Site.ErrorReport(ex);
                return "ERROR, unexpected exception during OnInstallDiagnostics";
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Rename an index if the old name exists and the new name does not.
        /// Used to migrate collection-defined indexes to the IX_cdef_ naming convention.
        /// </summary>
        private static void renameIndexIfExists(Contensive.BaseClasses.CPBaseClass cp, string tableName, string oldIndexName, string newIndexName) {
            try {
                cp.Db.ExecuteNonQuery($"IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('{tableName}') AND name='{oldIndexName}') AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('{tableName}') AND name='{newIndexName}') EXEC sp_rename '{tableName}.{oldIndexName}', '{newIndexName}', 'INDEX'");
            } catch (Exception) {
                // -- ignore errors, index may not exist on this database
            }
        }
    }
}
