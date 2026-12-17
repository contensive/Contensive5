
using System;

namespace Contensive.BaseClasses.LayoutBuilder {
    /// <summary>
    /// A tabular list of data rows with filters on the left.
    /// </summary>
    public abstract class LayoutBuilderListBaseClass : LayoutBuilderBaseClass {
        /// <summary>
        /// Constructor. Set callbackAddonGuid before accessing query properties (sqlSearchTerm, sqlOrderBy, pagination).
        /// </summary>
        [Obsolete("Deprecated. Use the constructor that accepts callbackAddonGuid to ensure per-addon property isolation.", false)]
        protected LayoutBuilderListBaseClass(CPBaseClass cp) : base(cp) { }
        /// <summary>
        /// Preferred constructor. The callbackAddonGuid identifies the addon for ajax callbacks and is used to persist search/filter values per-addon.
        /// </summary>
        protected LayoutBuilderListBaseClass(CPBaseClass cp, string callbackAddonGuid) : base(cp) {
            _constructorCallbackAddonGuid = callbackAddonGuid;
        }
        /// <summary>
        /// The callbackAddonGuid passed to the constructor for use by the derived class during initialization.
        /// </summary>
        protected string _constructorCallbackAddonGuid { get; }
        //
        /// <summary>
        /// The sql search term used to filter the data set when a user types the term into the search box.
        /// </summary>
        public abstract string sqlSearchTerm { get; }
        //
        /// <summary>
        /// The sql orderby clause used to order the data set. Created from the user clicking on a column header.
        /// </summary>
        [Obsolete("Deprecated. Use sortField and sortDirection instead to build your own ORDER BY clause.", false)]
        public abstract string sqlOrderBy { get; }
        /// <summary>
        /// The column name currently being sorted by the user clicking a sortable column header.
        /// Empty string if no sort is active. Use with sortDirection to build your ORDER BY clause.
        /// </summary>
        public abstract string sortField { get; }
        /// <summary>
        /// The current sort direction: "asc", "desc", or "" (empty = no sort).
        /// Tri-state cycle: first click = asc, second click = desc, third click = cleared.
        /// </summary>
        public abstract string sortDirection { get; }
        /// <summary>
        /// reset pagination back to page 1. Use to force the view to page when when the query filter changes.
        /// Mus tbe called before accessing pagination fields or query elements.
        /// </summary>
        public abstract void paginationReset();
        /// <summary>
        /// The default records per page to be displayed. The user may make changes, reflected in paginationPageSize
        /// </summary>
        public abstract int paginationPageSizeDefault { get; set; }
        /// <summary>
        /// records per page to be displayed. If the user has not changed it, this is paginationPageSizeDefault
        /// </summary>
        public abstract int paginationPageSize { get; }
        /// <summary>
        /// 1-based page number
        /// </summary>
        public abstract int paginationPageNumber { get; }
        /// <summary>
        /// In the pagination section, this phrase replaces the word 'records' in '# records found'
        /// </summary>
        public abstract string  paginationRecordAlias { get; set; }
        /// <summary>
        /// adds this name/url as an ellipse menu item to the current column
        /// </summary>
        /// <param name="name"></param>
        /// <param name="url"></param>
        public abstract void addRowEllipseMenuItem(string name, string url);
        //
        // ----------------------------------------------------------------------------------------------------
        /// <summary>
        /// Add padding around the body
        /// </summary>
        public abstract int reportRowLimit { get; }
        //
        // ----------------------------------------------------------------------------------------------------
        /// <summary>
        /// The total records in the dataset, not just what is displayed on the page
        /// </summary>
        public abstract int recordCount { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        /// <summary>
        /// 
        /// </summary>
        [Obsolete("Deprecated. use addHidden() to add a formId hidden tag", false)] public abstract string formId { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        //
        [Obsolete("Deprecated. Saved reports are no longer supported.", false)] public abstract string guid { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        //
        [Obsolete("Deprecated. Saved reports are no longer supported.", false)] public abstract string name { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract string columnName { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract string columnCaption { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        /// <summary>
        /// Set the column caption with raw HTML content that will NOT be encoded.
        /// Use this for captions that contain intentional HTML such as checkbox inputs.
        /// </summary>
        public abstract string columnCaptionHtml { set; }
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract string columnCaptionClass { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract string columnCellClass { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract bool columnSortable { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract bool columnVisible { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract bool columnDownloadable { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract int columnWidthPercent { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        /// <summary>
        /// CSS width value applied as an inline style on the column header and cells (e.g. "20px", "10%", "auto").
        /// When non-empty this takes precedence over columnWidthPercent. Default is empty (no inline width).
        /// </summary>
        public abstract string columnWidth { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract void addColumn();
        //
        //====================================================================================================
        /// 
        public abstract void addColumn(ReportListColumnBaseClass column);
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract void addRow();
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract bool excludeRowFromDownload { get; set; }
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract void addRowClass(string styleClass);
        //
        // ----------------------------------------------------------------------------------------------------
        /// <summary>
        /// set the cell content for the current row. Content is HTML-encoded before rendering.
        /// Use setCellHtml() to pass pre-built HTML that should not be encoded.
        /// </summary>
        /// <param name="content"></param>
        public abstract void setCell(string content);
        /// <summary>
        /// set the cell content for the current row. reportContent is HTML-encoded before rendering.
        /// Use setCellHtml() to pass pre-built HTML that should not be encoded.
        /// </summary>
        /// <param name="reportContent"></param>
        /// <param name="downloadContent"></param>
        public abstract void setCell(string reportContent, string downloadContent);
        /// <summary>
        /// Set the cell with raw HTML content that will NOT be encoded. Use this for cells containing
        /// intentional HTML markup such as links, checkboxes, form inputs, or formatting tags.
        /// </summary>
        /// <param name="htmlContent"></param>
        public abstract void setCellHtml(string htmlContent);
        /// <summary>
        /// Set the cell with raw HTML content that will NOT be encoded. Use this for cells containing
        /// intentional HTML markup such as links, checkboxes, form inputs, or formatting tags.
        /// The downloadContent is used for CSV export.
        /// </summary>
        /// <param name="htmlContent"></param>
        /// <param name="downloadContent"></param>
        public abstract void setCellHtml(string htmlContent, string downloadContent);
        /// <summary>
        /// set the cell content for the current row.
        /// </summary>
        /// <param name="reportContent"></param>
        /// <param name="downloadContent"></param>
        public abstract void setCell(string reportContent, int downloadContent);
        /// <summary>
        /// set the cell content for the current row.
        /// </summary>
        /// <param name="reportContent"></param>
        /// <param name="downloadContent"></param>
        public abstract void setCell(string reportContent, double downloadContent);
        /// <summary>
        /// set the cell content for the current row.
        /// </summary>
        /// <param name="reportContent"></param>
        /// <param name="downloadContent"></param>
        public abstract void setCell(string reportContent, DateTime downloadContent);
        /// <summary>
        /// set the cell content for the current row.
        /// </summary>
        /// <param name="reportContent"></param>
        /// <param name="downloadContent"></param>
        public abstract void setCell(string reportContent, bool downloadContent);
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract void setCell(int content);
        public abstract void setCell(int content, int downloadContent);
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract void setCell(double content);
        public abstract void setCell(double content, double downloadContent);
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract void setCell(bool content);
        public abstract void setCell(bool content, bool downloadContent);
        //
        // ----------------------------------------------------------------------------------------------------
        //
        public abstract void setCell(DateTime? content);
        public abstract void setCell(DateTime? content, DateTime? downloadContent);
        //
        // ----------------------------------------------------------------------------------------------------
        /// <summary>
        ///  See allowDownloadButton for download details.  
        /// </summary>
        [Obsolete("Deprecated. See allowDownloadButton for download details.", false)] public abstract bool addCsvDownloadCurrentPage { get; set; }

        //
        [Obsolete("Deprecated. Use addFormHidden()", false)]
        public override string formid {
            get {
                return formId_local;
            }
            set {
                addFormHidden("formid", value);
                formId_local = value;
            }
        }
        private string formId_local = "";
    }
    //
    //====================================================================================================
    /// <summary>
    /// The data used to build a column
    /// </summary>
    public class ReportListColumnBaseClass {
        public string name { get; set; }
        public string caption { get; set; }
        /// <summary>
        /// When true, the caption contains raw HTML that should NOT be encoded.
        /// </summary>
        public bool captionIsHtml { get; set; } = false;
        public string captionClass { get; set; }
        public string cellClass { get; set; }
        public bool sortable { get; set; } = false;
        public bool visible { get; set; } = true;
        public bool downloadable { get; set; } = false;
        /// <summary>
        /// set as an integer between 1 and 100. This value will be added as the width of the column in a style tag.
        /// 0 (default) means no width style is applied and the browser auto-sizes the column.
        /// </summary>
        public int columnWidthPercent { get; set; } = 0;
        /// <summary>
        /// CSS width value applied as an inline style on the column header and cells (e.g. "20px", "10%", "auto").
        /// When non-empty this takes precedence over columnWidthPercent. Default is empty (no inline width).
        /// </summary>
        public string columnWidth { get; set; } = "";
    }
    //
    public class EllipseMenuItem {
        public string name { get; set; }
        public string url { get; set; }
    }
}
