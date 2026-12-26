
using System;

namespace Contensive.Models.Db {
    /// <summary>
    /// record to track persistent cookie. Small footprint because we want to save an archive
    /// </summary>
    public class VisitorModel : DbBaseModel {
        //
        //====================================================================================================
        /// <summary>
        /// table definition
        /// </summary>
        public static DbBaseTableMetadataModel tableMetadata { get; } = new DbBaseTableMetadataModel("visitors", "ccvisitors", "default", false);
        //
        //====================================================================================================
        /// <summary>
        /// The last people record associated with this visitor (not necessarily authenticated)
        /// </summary>
        public int memberId { get; set; }
        /// <summary>
        /// if true, this visitor is from a bot. Used to housekeep unneeded visitors
        /// </summary>
        public bool bot { get; set; }
        /// <summary>
        /// the browser string prsented by the client browser during the visit. Used to housekeep unneeded visitors
        /// </summary>
        public bool cookieSupport { get; set; }
        /// <summary>
        /// Hash of IP+UserAgent used to group cookie-less requests into a single visitor
        /// </summary>
        public string fingerprint { get; set; }
        /// <summary>
        /// The date and time of the most recent visit by this visitor. Updated on every page hit via direct SQL.
        /// Used by housekeeping to archive inactive visitors without requiring a join to ccvisits.
        /// </summary>
        public DateTime? lastVisitTime { get; set; }
    }
}
