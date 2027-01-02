<%@ Page Language="C#" %>
<script runat="server">
    //
    // Lightweight catch-all handler for URLs that don't match any Contensive route.
    // Runs the PreRouteSecurityFilter (in-memory check, no Contensive session)
    // and returns 403 for blocked IPs or 404 for clean unmatched requests.
    // If the cache was cleared after the site loaded its routes, for example by an install, a clean unmatched
    // request goes to default.aspx instead of 404, because the address can be new.
    //
    void Page_Load() {
        //
        // -- keep the content created here for 401, 403, 404, etc. Without this, IIS replaces it with its own error page
        Response.TrySkipIisCustomErrors = true;
        try {
            //
            // -- skip root path (let default.aspx handle it).
            // -- The route constraint in ConfigurationClass.loadRouteMap also excludes empty paths,
            // -- but this guard protects against the catch-all matching "/" in case the constraint
            // -- is not yet deployed (aspx files are runtime-compiled, ConfigurationClass is not).
            string rawUrl = (Request.RawUrl ?? "").Split('?')[0].TrimEnd('/');
            if (string.IsNullOrEmpty(rawUrl)) {
                Server.Transfer("~/default.aspx");
                return;
            }
            //
            // -- get client IP (only use X-Forwarded-For if site is configured to trust it)
            string ip = Request.ServerVariables["REMOTE_ADDR"] ?? "";
            if (PreRouteSecurityFilter.TrustForwardedFor) {
                string forwardedFor = Request.ServerVariables["HTTP_X_FORWARDED_FOR"] ?? "";
                if (!string.IsNullOrEmpty(forwardedFor)) {
                    ip = forwardedFor.Split(',')[0].Trim();
                }
            }
            //
            string requestPath = (Request.Path ?? "").ToLowerInvariant();
            string queryString = (Request.QueryString != null ? Request.QueryString.ToString() : "").ToLowerInvariant();
            string userAgent = (Request.UserAgent ?? "").ToLowerInvariant();
            //
            var result = PreRouteSecurityFilter.Check(ip, requestPath, queryString, userAgent);
            //
            if (result == PreRouteSecurityFilter.FilterResult.Block403) {
                Response.StatusCode = 403;
                Response.StatusDescription = "Forbidden";
                Response.Write("403 Forbidden");
            } else if (ConfigurationClass.isRouteMapCleared()) {
                //
                // -- the address can be new, for example after an install. default.aspx answers with the current routes, or its own 404, and restarts the site
                Server.Transfer("~/default.aspx");
                return;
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
