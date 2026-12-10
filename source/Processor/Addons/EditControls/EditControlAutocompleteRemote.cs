
using Contensive.BaseClasses;
using Contensive.Processor.Models.Domain;
using Contensive.Processor.Models.Domain.EditControl;
using NLog;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Contensive.Processor.Addons.EditControls {
    //
    //====================================================================================================
    /// <summary>
    /// endpoint for edit control autocomplete
    /// uses jquery autocomplete
    /// Expects 2 request parameters:
    /// - token: an encrypted object that includes the autocomplete's settings
    /// - term: the term to search for
    /// </summary>
    public class EditControlAutocompleteRemote : AddonBaseClass {
        //
        // static logger
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        //
        //====================================================================================================
        /// <summary>
        /// entry point for addon
        /// </summary>
        /// <param name="cpBase"></param>
        /// <returns></returns>
        public override object Execute(CPBaseClass cpBase) {
            CPClass cp = (CPClass)cpBase;
            var result = new List<ResponseEditControlAutocompleteModel>();
            try {
                //
                // -- security is provided by the encrypted token, so no authentication is required, letting this edit control be used in public forms
                //
                // -- rate limit: 1-second cooldown per visit to prevent abuse
                if (cp.Security.CheckRateLimit("autocomplete", 1)) { return result; }
                //
                // -- decrypt and deserialize the token
                string encryptedToken = cp.Doc.GetText("token");
                string settingsJson = cp.Security.DecryptTwoWay(encryptedToken);
                if (string.IsNullOrEmpty(settingsJson)) { return result; }
                EditControlAutocompleteSettingsModel settings = cp.JSON.Deserialize<EditControlAutocompleteSettingsModel>(settingsJson);
                if (settings == null) { return result; }
                //
                // -- validate token expiration
                if (string.IsNullOrEmpty(settings.expires)) { return result; }
                if (!DateTime.TryParseExact(settings.expires, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime expiry)) { return result; }
                if (expiry < cp.core.dateTimeNowMockable) { return result; }
                //
                // -- validate content exists
                if (string.IsNullOrEmpty(settings.content)) { return result; }
                var contentMeta = ContentMetadataModel.createByUniqueName(cp.core, settings.content);
                if (contentMeta == null || contentMeta.id <= 0) { return result; }
                //
                // -- validate nameField and idField against content metadata
                string nameField = string.IsNullOrEmpty(settings.nameField) ? "name" : settings.nameField;
                string idField = string.IsNullOrEmpty(settings.idField) ? "id" : settings.idField;
                if (!contentMeta.containsField(cp.core, nameField)) { return result; }
                if (!contentMeta.containsField(cp.core, idField)) { return result; }
                //
                // -- validate sort fields
                string sortFieldList = string.IsNullOrEmpty(settings.sortFieldList) ? $"{nameField},{idField}" : settings.sortFieldList;
                foreach (string sortPart in sortFieldList.Split(',')) {
                    string fieldOnly = sortPart.Trim();
                    if (fieldOnly.EndsWith(" asc", StringComparison.OrdinalIgnoreCase)) { fieldOnly = fieldOnly.Substring(0, fieldOnly.Length - 4).Trim(); }
                    if (fieldOnly.EndsWith(" desc", StringComparison.OrdinalIgnoreCase)) { fieldOnly = fieldOnly.Substring(0, fieldOnly.Length - 5).Trim(); }
                    if (!string.IsNullOrEmpty(fieldOnly) && !contentMeta.containsField(cp.core, fieldOnly)) { return result; }
                }
                //
                // -- validate sqlCriteria does not contain dangerous SQL keywords
                if (!validateSqlCriteria(settings.sqlCriteria)) { return result; }
                //
                // -- validate search term
                string filterTerm = cp.Doc.GetText("term");
                if (string.IsNullOrEmpty(filterTerm)) { return result; }
                //
                // -- build criteria and execute query
                string sqlcriteria = string.IsNullOrEmpty(settings.sqlCriteria) ? "" : $"({settings.sqlCriteria})and";
                sqlcriteria = $"{sqlcriteria}({nameField} like {cp.Db.EncodeSQLTextLike(filterTerm)})";
                using (CPCSBaseClass cs = cp.CSNew()) {
                    if (cs.Open(settings.content, sqlcriteria, sortFieldList, true, $"{nameField},{idField}")) {
                        do {
                            result.Add(new ResponseEditControlAutocompleteModel {
                                label = cs.GetText(nameField),
                                value = cs.GetText(idField)
                            });
                            cs.GoNext();
                        } while (cs.OK());
                    }
                }
                //
                // -- record action for rate limiting
                cp.Security.RecordAction("autocomplete");
                return result;
            } catch (Exception ex) {
                logger.Error(ex, $"{cp.core.logCommonMessage}");
                throw;
            }
        }
        //
        //====================================================================================================
        /// <summary>
        /// Defense-in-depth validation of SQL criteria from the decrypted token.
        /// The primary protection is the encryption; this blocks obvious injection patterns
        /// in case a token is forged.
        /// </summary>
        private static bool validateSqlCriteria(string criteria) {
            if (string.IsNullOrEmpty(criteria)) { return true; }
            string upper = criteria.ToUpperInvariant();
            string[] forbidden = { "DROP ", "DELETE ", "UPDATE ", "INSERT ", "EXEC ", "EXECUTE ", "ALTER ", "CREATE ", "TRUNCATE ", "--", "/*", "*/", "XP_", "SP_", ";" };
            foreach (string keyword in forbidden) {
                if (upper.Contains(keyword)) { return false; }
            }
            return true;
        }
    }
    //
    // -- responseModel
    internal class ResponseEditControlAutocompleteModel {
        public string label { get; set; }
        public string value { get; set; }
        public string url { get; set; }
        public string type { get; set; }
    }
}
