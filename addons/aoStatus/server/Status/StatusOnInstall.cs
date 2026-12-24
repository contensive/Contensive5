
using Contensive.BaseClasses;
using System;
//
namespace Contensive.Addons.Status {
    /// <summary>
    /// OnInstall addon. Sets "Status Endpoint Detail" to false on upgrade so that
    /// unauthenticated /status requests do not expose diagnostic details by default.
    /// Admins always see details regardless of this property.
    /// </summary>
    public class StatusOnInstall : AddonBaseClass {
        //
        public override object Execute(CPBaseClass cp) {
            try {
                cp.Site.SetProperty("Status Endpoint Detail", "false");
            } catch (Exception ex) {
                cp.Site.ErrorReport(ex);
            }
            return string.Empty;
        }
    }
}
