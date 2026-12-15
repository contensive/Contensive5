
using System;
using Contensive.Models.Db;
using Contensive.Processor.Controllers;
using NLog;
using static Contensive.Processor.Constants;
//
namespace Contensive.Processor.Addons.Tools {
    //
    /// <summary>
    /// Admin tool: Convert Text Passwords to Hashed Passwords.
    /// Searches all People records that have a plain text password but no password hash,
    /// creates the hash, and optionally clears the plain text based on the site property "clear admin password on hash".
    /// Admin only. Declared in aoBase51.xml (Type Tool, Category Advanced).
    /// </summary>
    public class ConvertToHashedPasswordToolClass : Contensive.BaseClasses.AddonBaseClass {
        //
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        //
        public override object Execute(Contensive.BaseClasses.CPBaseClass cpBase) {
            return get(((CPClass)cpBase).core);
        }
        //
        public static string get(CoreController core) {
            try {
                string button = core.docProperties.getText("button");
                if (button.Equals(ButtonCancel)) { return string.Empty; }
                //
                var layout = core.cpParent.AdminUI.CreateLayoutBuilder();
                layout.title = "Convert Text Passwords to Hashed Passwords";
                layout.description = "This tool searches all People records that have a plain text password but no password hash, creates the hash using the current algorithm (SHA512 salted with the record GUID), and optionally clears the plain text password based on the site property \"clear admin password on hash\".";
                //
                if (!core.session.isAuthenticatedAdmin()) {
                    layout.body = AdminUIController.getFormBodyAdminOnly();
                    layout.addFormButton(ButtonCancel);
                    return layout.getHtml();
                }
                //
                bool clearPlainText = core.siteProperties.clearAdminPasswordOnHash;
                string body = "";
                //
                if (button.Equals(ButtonRun)) {
                    int convertedCount = 0;
                    int skippedNoGuid = 0;
                    int errorCount = 0;
                    int totalChecked = 0;
                    //
                    // -- query for records with a password but no passwordHash
                    using (var cs = new CsModel(core)) {
                        cs.open("People", "(password is not null)and(password<>'')and(passwordHash is null or passwordHash='')", "id", true, 0, "id,ccguid,password,passwordHash,passwordModifiedDate");
                        while (cs.ok()) {
                            totalChecked++;
                            try {
                                string ccguid = cs.getText("ccguid");
                                string plainTextPassword = cs.getText("password");
                                //
                                if (string.IsNullOrEmpty(ccguid)) {
                                    skippedNoGuid++;
                                    cs.goNext();
                                    continue;
                                }
                                //
                                var hashInfo = AuthController.createPasswordHash_current(core, plainTextPassword, ccguid);
                                cs.set("passwordHash", hashInfo.text);
                                cs.set("passwordModifiedDate", DateTime.Now);
                                if (clearPlainText) {
                                    cs.set("password", "");
                                }
                                convertedCount++;
                            } catch (Exception ex) {
                                errorCount++;
                                logger.Error(ex, $"{core.logCommonMessage},ConvertToHashedPasswordTool, error converting record");
                            }
                            cs.goNext();
                        }
                    }
                    //
                    // -- invalidate the People table cache so stale records are not served
                    if (convertedCount > 0) {
                        DbBaseModel.invalidateCacheOfTable<PersonModel>(core.cpParent);
                    }
                    //
                    body += "<p>Conversion complete.</p>";
                    body += $"<p>Records checked: {totalChecked}</p>";
                    body += $"<p>Passwords converted to hash: {convertedCount}</p>";
                    if (clearPlainText) {
                        body += "<p>Plain text passwords were cleared (site property \"clear admin password on hash\" is true).</p>";
                    } else {
                        body += "<p>Plain text passwords were left in place (site property \"clear admin password on hash\" is false).</p>";
                    }
                    if (skippedNoGuid > 0) {
                        body += $"<p>Skipped (no ccguid): {skippedNoGuid}</p>";
                    }
                    if (errorCount > 0) {
                        body += $"<p>Errors: {errorCount}</p>";
                    }
                } else {
                    //
                    // -- show info before run
                    int pendingCount = 0;
                    using (var dt = core.db.executeQuery("select count(*) as cnt from ccmembers where (password is not null)and(password<>'')and(passwordHash is null or passwordHash='')")) {
                        if (dt.Rows.Count > 0) {
                            pendingCount = GenericController.getInteger(dt.Rows[0]["cnt"]);
                        }
                    }
                    body += $"<p>Found {pendingCount} People record(s) with a plain text password and no password hash.</p>";
                    body += $"<p>Clear plain text password on hash: <b>{(clearPlainText ? "Yes" : "No")}</b> (site property \"clear admin password on hash\")</p>";
                    if (pendingCount == 0) {
                        body += "<p>No records need conversion.</p>";
                    } else {
                        body += "<p>Click Run to convert these passwords to hashed passwords.</p>";
                    }
                }
                //
                layout.body = body;
                layout.addFormButton(ButtonCancel);
                layout.addFormButton(ButtonRun);
                return layout.getHtml();
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                return string.Empty;
            }
        }
    }
}
