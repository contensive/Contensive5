<%@ Page Language="C#" %>
<script runat="server">
    //
    // Lightweight catch-all handler for URLs that don't match any Contensive route.
    // Runs the PreRouteSecurityFilter (in-memory check, no Contensive session)
    // and returns 403 for blocked IPs or 404 for clean unmatched requests.
    //
    void Page_Load() {
        try {
            //
            // -- get client IP (prefer X-Forwarded-For for reverse proxy)
            string ip = Request.ServerVariables["REMOTE_ADDR"] ?? "";
            string forwardedFor = Request.ServerVariables["HTTP_X_FORWARDED_FOR"] ?? "";
            if (!string.IsNullOrEmpty(forwardedFor)) {
                ip = forwardedFor.Split(',')[0].Trim();
            }
            //
            string requestPath = (Request.Path ?? "").ToLowerInvariant();
            string queryString = (Request.QueryString?.ToString() ?? "").ToLowerInvariant();
            string userAgent = (Request.UserAgent ?? "").ToLowerInvariant();
            //
            var result = PreRouteSecurityFilter.Check(ip, requestPath, queryString, userAgent);
            //
            if (result == PreRouteSecurityFilter.FilterResult.Block403) {
                Response.StatusCode = 403;
                Response.StatusDescription = "Forbidden";
                Response.Write("403 Forbidden");
            } else {
                Response.StatusCode = 404;
                Response.StatusDescription = "Not Found";
                Response.Write("404 Not Found");
            }
            Response.End();
        } catch (System.Threading.ThreadAbortException) {
            // Response.End() throws ThreadAbortException in ASP.NET -- expected
        } catch (Exception) {
            Response.StatusCode = 404;
            Response.Write("404 Not Found");
        }
    }
</script>
