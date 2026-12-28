
using Newtonsoft.Json;
using System;
using System.Net;

namespace Contensive.Processor.Controllers {
    /// <summary>
    /// Templating controller. Renders Mustache templates using Stubble.Core.
    /// Case-insensitive key lookup is enabled to maintain compatibility with
    /// the legacy Nustache renderer.
    /// </summary>
    public class MustacheController {
        //
        private readonly CPClass cp;
        //
        private static readonly Stubble.Core.StubbleVisitorRenderer stubble =
            new Stubble.Core.Builders.StubbleBuilder()
                .Configure(settings => {
                    settings.SetIgnoreCaseOnKeyLookup(true);
                })
                .Build();
        //
        //====================================================================================================
        /// <summary>
        /// Constructor
        /// </summary>
        public MustacheController(CPClass cp) {
            this.cp = cp;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Render a Mustache template with the given data object.
        /// </summary>
        public string renderStringToString(string template, object dataSet) {
            if (string.IsNullOrEmpty(template)) {
                return string.Empty;
            }
            if (dataSet is null) {
                return template;
            }
            string result = stubble.Render(template, dataSet);
            //
            // -- ask the session, not cp.User. cp.User creates a guest user when there is none (tasks, cli, no app)
            if (cp.core?.session?.isDebugging() == true) {
                try {
                    string json = serializeDataSetForDebug(dataSet);
                    string encodedJson = WebUtility.HtmlEncode(json);
                    string modalId = $"afwDebug_{Guid.NewGuid().ToString("N").Substring(0, 8)}";
                    result += $"<div class=\"afwMustacheDebug\">"
                        + $"<a href=\"#\" class=\"text-muted small\" data-bs-toggle=\"modal\" data-bs-target=\"#{modalId}\">{{ }}</a>"
                        + $"</div>"
                        + $"<div class=\"modal fade\" id=\"{modalId}\" tabindex=\"-1\">"
                        + $"<div class=\"modal-dialog modal-lg modal-dialog-scrollable\">"
                        + $"<div class=\"modal-content\">"
                        + $"<div class=\"modal-header\">"
                        + $"<h5 class=\"modal-title\">Mustache Data</h5>"
                        + $"<button type=\"button\" class=\"btn-close\" data-bs-dismiss=\"modal\"></button>"
                        + $"</div>"
                        + $"<div class=\"modal-body\">"
                        + $"<pre style=\"max-height:70vh;overflow:auto;font-size:12px;\">{encodedJson}</pre>"
                        + $"</div>"
                        + $"</div>"
                        + $"</div>"
                        + $"</div>";
                } catch (Exception ex) {
                    logger.Warn(ex, $"{cp.core.logCommonMessage},MustacheController.renderStringToString, debug serialization failed");
                }
            }
            return result;
        }
        //
        //====================================================================================================
        /// <summary>
        /// Serialize the data object to indented JSON for debug display.
        /// Uses ReferenceLoopHandling.Ignore to handle circular references.
        /// </summary>
        private static string serializeDataSetForDebug(object dataSet) {
            return JsonConvert.SerializeObject(dataSet, Formatting.Indented, new JsonSerializerSettings {
                ReferenceLoopHandling = ReferenceLoopHandling.Ignore
            });
        }
        //
        //====================================================================================================
        /// <summary>
        /// nlog class instance
        /// </summary>
        private static readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
    }
}
