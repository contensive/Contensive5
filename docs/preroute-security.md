# Pre-Route Security Filter

## Problem

Contensive routes requests through the ASP.NET `RouteTable` (IIS) or `MapFallback` (WebApi). URLs that don't match any registered route never reach Contensive — IIS or Kestrel returns 404 directly. This means the aoSecurity `AbuseDetectionAddon` (which runs as an `onPageStartEvent` addon) never sees malicious requests like path-traversal probes (`/../../../etc/passwd`) or scanner probes (`/wp-admin`, `/.env`).

## Solution

A lightweight static class (`PreRouteSecurityFilter`) runs before the Contensive pipeline and catches unmatched URLs. It uses in-memory data structures for the fast path and only instantiates `CPClass` (no session, no HTTP context) on the rare write path when blocking an IP.

## How It Works

```
Request arrives
     |
     v
[Static files served directly - filter not involved]
     |
     v
PreRouteSecurityFilter.Check()  <-- in-memory only, no DB
     |
     +-- Private/localhost IP --> Allow (404)
     +-- Blocked IP (ConcurrentDictionary lookup) --> 403
     +-- Pattern match against path/url/user-agent
           |
           +-- No match --> Allow (404)
           +-- Match --> increment suspicious counter
                 |
                 +-- Under threshold --> Allow (404)
                 +-- Over threshold --> BlockIp() on background thread --> 403
```

### Fast Path (every request)

- `ConcurrentDictionary<string, DateTime>` lookup for blocked IPs
- Substring pattern matching against in-memory `List<string>` collections
- No database access, no `CPClass` instantiation

### Write Path (rare — only when blocking)

- `CPClass(appName)` created with no session on a `ThreadPool` background thread
- Writes to `aoIpBlockList` and `aoSecurityEvents` via direct SQL
- IP added to in-memory blocked set immediately (DB write is async)

### Pattern Refresh

Patterns and blocked IPs reload from the database every 5 minutes. Only one thread refreshes at a time (`Interlocked.CompareExchange` gate). The volatile `PatternSet` reference is swapped atomically so readers never block.

## Integration

### IIS (iisDefaultSite)

A catch-all route `{*url}` is registered **after** all Contensive routes in `ConfigurationClass.loadRouteMap()`. It maps to `SecurityCatchAll.aspx`, a minimal page that calls `PreRouteSecurityFilter.Check()` and returns 403 or 404. If the cache was cleared after the site loaded its routes, for example by an install, a request that is not blocked goes to `default.aspx` instead of 404: the address can be new. `default.aspx` answers with the current routes, or its own 404, and restarts the site. After the restart the same address gets the normal 404. With Redis this check is off. The catch-all is re-added on every route reload so it survives `RouteTable.Routes.Clear()`.

`PreRouteSecurityFilter.Initialize()` is called in `Global.asax Application_Start`.

**Files:**
- `PreRouteSecurityFilter.cs` — the filter class
- `SecurityCatchAll.aspx` — catch-all route handler
- `ConfigurationClass.cs` — catch-all route registration
- `Global.asax.cs` — initialization call

### WebApi (ASP.NET Core / nginx)

An `app.Use()` middleware is registered after `UseStaticFiles()` but before `MapFallback()`. It calls `PreRouteSecurityFilter.Check()` and short-circuits with 403 for blocked requests. Static files (CSS, JS, images) are served before the middleware runs, so there is no overhead on static content.

`PreRouteSecurityFilter.Initialize()` is called during app startup.

**Files:**
- `PreRouteSecurityFilter.cs` — the filter class
- `Program.cs` — initialization and middleware registration

## Database Tables

The filter shares tables with the aoSecurity collection (direct SQL, no assembly dependency):

| Table | Usage |
|-------|-------|
| `aoSecurityUrlPatterns` | Read patterns (path, url, user-agent) on init and refresh |
| `aoIpBlockList` | Read existing blocks on init/refresh; write new blocks |
| `aoSecurityEvents` | Write security events when blocking an IP |

If the aoSecurity collection is not installed (tables don't exist), the filter silently uses empty patterns and allows all requests through.

## Configuration

The filter reads the same site settings as `AbuseDetectionAddon`:

| Setting | Default | Description |
|---------|---------|-------------|
| `AbuseDetect_SuspiciousLimit` | 5 | Suspicious requests before auto-block |
| `AbuseDetect_BlockMinutes` | 1440 | Block duration in minutes (24h) |
| `AbuseDetect_WindowSeconds` | 60 | Time window for counting suspicious requests |

## Testing

Both filter classes expose `InitializeForTesting()` to seed patterns and thresholds without a database connection:

```csharp
PreRouteSecurityFilter.InitializeForTesting(
    new PreRouteSecurityFilter.PatternSet {
        pathPatterns = new List<string> { "/.env", "/wp-admin" },
        urlPatterns = new List<string> { "../", "..%2f" },
        userAgentPatterns = new List<string> { "nikto", "sqlmap" }
    },
    suspiciousLimit: 3,
    blockMinutes: 60,
    windowSeconds: 30
);

var result = PreRouteSecurityFilter.Check("203.0.113.1", "/.env", "", "Mozilla/5.0");
// result == FilterResult.Allow (first hit, under threshold)
```

## Relationship to AbuseDetectionAddon

The pre-route filter and `AbuseDetectionAddon` are complementary:

- **AbuseDetectionAddon** handles routed requests (pages, admin, remote methods) with full Contensive context (session, rate limiting, user-agent checks)
- **PreRouteSecurityFilter** handles unrouted requests (404-bound URLs) with no Contensive overhead

Both write to the same `aoIpBlockList` table, so a block created by either one is enforced by both. The pre-route filter reloads blocked IPs from the database every 5 minutes, picking up blocks created by the addon (and vice versa via the addon's cache).
