//
using System;
using Contensive.Processor.Controllers;
using static Contensive.Processor.Constants;
using Contensive.Processor.Properties;
//
namespace Contensive.Processor.Addons.Primitives {
    public class EmailUnsubscribeClass : Contensive.BaseClasses.AddonBaseClass {
        //
        //====================================================================================================
        /// <summary>
        /// Remote method endpoint for email unsubscribe.
        /// URL: ?remotemethodaddon=emailUnsubscribe&token={encryptedEmail}
        /// The token is the recipient's email address encrypted with two-way AES.
        /// </summary>
        /// <param name="cp"></param>
        /// <returns></returns>
        public override object Execute(Contensive.BaseClasses.CPBaseClass cp) {
            try {
                CoreController core = ((CPClass)cp).core;
                //
                // -- decrypt the token to get the email address
                string token = core.docProperties.getText("token");
                if (string.IsNullOrWhiteSpace(token)) {
                    return cp.Content.GetCopy("Default Email Blocked Response Page", Resources.defaultEmailBlockedResponsePage);
                }
                string recipientEmail = SecurityController.decryptTwoWay(core, token);
                if (string.IsNullOrWhiteSpace(recipientEmail)) {
                    return cp.Content.GetCopy("Default Email Blocked Response Page", Resources.defaultEmailBlockedResponsePage);
                }
                //
                // -- block the email address
                EmailController.blockEmailAddress(core, recipientEmail);
                return cp.Content.GetCopy("Default Email Blocked Response Page", Resources.defaultEmailBlockedResponsePage);
            } catch (Exception ex) {
                cp.Site.ErrorReport(ex);
            }
            return "";
        }
    }
}
