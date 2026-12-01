
using System;
using Contensive.Processor.Controllers;
using NLog;
using static Contensive.Processor.Constants;
//
namespace Contensive.Processor.Addons.Tools {
    //
    /// <summary>
    /// Admin tool: Clear Page Cache. Bumps the page cache epoch, so every stored anonymous page entry misses on its next lookup on every server.
    /// Admin only. Declared in aoBase51.xml (Type Tool, Category Advanced).
    /// </summary>
    public class ClearPageCacheToolClass : Contensive.BaseClasses.AddonBaseClass {
        //
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        //
        //====================================================================================================
        /// <summary>
        /// addon method, deliver the admin tool form. Blank return on cancel.
        /// </summary>
        public override object Execute(Contensive.BaseClasses.CPBaseClass cpBase) {
            return get(((CPClass)cpBase).core);
        }
        //
        public static string get(CoreController core) {
            try {
                string button = core.docProperties.getText("button");
                if (button.Equals(ButtonCancel)) { return string.Empty; }
                var layout = core.cpParent.AdminUI.CreateLayoutBuilder();
                layout.title = "Clear Page Cache";
                layout.description = "Use this tool to discard every cached anonymous page. The next request for each page is rendered again and stored again. Pages are also cleared automatically when an administrator or content manager saves changes, and when a collection is installed.";
                if (!core.session.isAuthenticatedAdmin()) {
                    layout.body = AdminUIController.getFormBodyAdminOnly();
                    layout.addFormButton(ButtonCancel);
                    return layout.getHtml();
                }
                string body = $"<p>Page Cache Mode is [{PageCacheController.getMode(core)}].</p>";
                if (button.Equals(ButtonClearPageCache)) {
                    PageCacheController.bumpEpoch(core, "admin Clear Page Cache tool", true);
                    body += "<p>The page cache was cleared.</p>";
                }
                layout.body = body;
                layout.addFormButton(ButtonCancel);
                layout.addFormButton(ButtonClearPageCache);
                return layout.getHtml();
            } catch (Exception ex) {
                logger.Error(ex, $"{core.logCommonMessage}");
                return string.Empty;
            }
        }
    }
}
