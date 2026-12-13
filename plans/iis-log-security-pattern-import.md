# IIS Log Security Pattern Import System

## Overview

A two-part toolchain for extracting malicious URL patterns from IIS logs and importing them into the Contensive `aoSecurityUrlPatterns` table across all sites.

1. **PowerShell script** (`Process-IISLog.ps1`) — runs on the dev machine, processes IIS logs, updates a master pattern list in the repo
2. **cc.exe command** (`--importSecurityPatterns`) — runs on each server, fetches the master list from GitHub, imports into the site database

## Workflow

```
[Server] RDP, copy IIS log to dev machine
   |
   v
[Dev machine] Run Process-IISLog.ps1 against the log
   |           - reads current master list from repo
   |           - extracts patterns using two-tier detection
   |           - excludes static assets
   |           - deduplicates against master list
   |           - writes updated master list
   v
[Dev machine] Review git diff, commit, push
   |
   v
[Server] cc.exe -a sitename --importSecurityPatterns
              - fetches master list from raw GitHub URL
              - skips patterns already in aoSecurityUrlPatterns
              - skips patterns matching link-alias entries
              - skips patterns matching remote method addons
              - inserts new patterns
```

## Part 1: PowerShell Script — `Process-IISLog.ps1`

### Location

`scripts/Process-IISLog.ps1` in the Contensive5 repo.

### Master Pattern List

**File:** `etc/securityUrlPatterns.txt`

**Format:** One pattern per line, tab-separated:

```
path	/.env
path	/wp-admin
path	/wp-login.php
path	/phpMyAdmin
url	../
url	union+select
user-agent	nikto
user-agent	sqlmap
```

- Column 1: `matchTarget` — one of `path`, `url`, `user-agent`
- Column 2: `pattern` — the substring to match (lowercase)
- Lines starting with `#` are comments
- File is sorted and deduplicated

### Usage

```powershell
.\scripts\Process-IISLog.ps1 -LogFile "C:\iislogs\u_ex241213.log"
```

Optional parameters:
- `-MasterListPath` — override the default master list location (defaults to `etc/securityUrlPatterns.txt` relative to repo root)

### Two-Tier Detection Logic

#### Tier 1: Known Malicious Patterns (Seed List)

The script ships with a hardcoded seed list of patterns that are **never legitimate on a Contensive site**. A single hit on any of these marks the requesting IP as malicious.

**Path patterns (Tier 1 seed list):**

| Category | Patterns |
|----------|----------|
| WordPress probes | `/wp-admin`, `/wp-login.php`, `/wp-content`, `/wp-includes`, `/xmlrpc.php`, `/wp-cron.php`, `/wp-config` |
| PHP probes | `.php` (any path ending in .php), `/phpmyadmin`, `/myadmin`, `/pma` |
| Config/secret files | `/.env`, `/.git`, `/.svn`, `/.htaccess`, `/.htpasswd`, `/web.config`, `/.aws`, `/.docker` |
| Path traversal | `../`, `..\\` |
| Shell/exploit | `/cgi-bin`, `/shell`, `/cmd`, `/eval`, `/exec`, `/system` |
| Scanner signatures | `/admin/config`, `/administrator`, `/jenkins`, `/actuator`, `/swagger`, `/api/v1`, `/graphql` |
| Database probes | `/mysql`, `/postgres`, `/mongodb`, `/redis`, `/elasticsearch` |
| Infrastructure | `/.well-known/security.txt` (legitimate but used by scanners when combined with other hits), `/server-status`, `/server-info` |
| Common exploit paths | `/vendor`, `/node_modules`, `/backup`, `/dump`, `/debug`, `/test`, `/temp`, `/tmp` |

**URL patterns (query string, Tier 1 seed list):**

| Category | Patterns |
|----------|----------|
| SQL injection | `union+select`, `union%20select`, `select+from`, `1=1`, `' or '`, `; drop `, `information_schema` |
| XSS | `<script`, `javascript:`, `onerror=`, `onload=`, `alert(` |
| Command injection | `; ls`, `; cat`, `| cat`, `$(`, `` ` `` |
| Path traversal in QS | `../`, `..%2f`, `..%5c` |

**User-Agent patterns (Tier 1 seed list):**

| Category | Patterns |
|----------|----------|
| Known scanners | `nikto`, `sqlmap`, `nmap`, `masscan`, `zgrab`, `nuclei`, `dirbuster`, `gobuster`, `wfuzz`, `ffuf` |
| Bots | `python-requests` (when combined with malicious paths), `curl` (when combined with malicious paths), `go-http-client` |

> Note: User-Agent patterns like `python-requests` and `curl` are only flagged when the IP also hits Tier 1 path/URL patterns — they are not malicious on their own.

#### Tier 2: Guilt by Association

Once an IP is flagged as malicious (hit at least 1 Tier 1 pattern), **all other paths that IP requested** become candidate patterns, with these exclusions:

- **Static asset extensions are excluded:** `.css`, `.js`, `.jpg`, `.jpeg`, `.png`, `.gif`, `.svg`, `.ico`, `.woff`, `.woff2`, `.ttf`, `.eot`, `.map`, `.webp`, `.avif`, `.mp4`, `.mp3`, `.webm`, `.pdf`, `.zip`, `.gz`, `.br`
- **Duplicate patterns already in the master list are excluded**

#### Processing Algorithm

```
1. Parse IIS log file (W3C extended format)
2. Build IP -> request list mapping
3. First pass: scan all requests against Tier 1 seed list
   - Mark any IP that hits a Tier 1 pattern as "malicious"
4. Second pass: for each malicious IP, collect all non-static-asset paths
   - Exclude the root path "/" (overly broad, would block the entire site)
5. Normalize all candidate patterns to lowercase
6. Load current master list from repo
7. Deduplicate candidates against master list
8. Append new patterns to master list
9. Sort and write master list
10. Output summary: N new patterns added, M total patterns
```

### IIS Log Format

The script parses W3C Extended Log Format. Key fields:

```
#Fields: date time s-ip cs-method cs-uri-stem cs-uri-query s-port cs-username c-ip cs(User-Agent) cs(Referer) sc-status sc-substatus sc-win32-status time-taken
```

The script reads the `#Fields` header to determine column positions dynamically (IIS log field order can vary).

## Part 2: cc.exe Command — `--importSecurityPatterns`

### New Files

- `source/Cli/Views/ImportSecurityPatternsCmd.cs` — command implementation

### Registration

Add to `mainClass.cs` switch statement:

```csharp
case "--importsecuritypatterns":
    if (isAppDisabled(cpServer, appName, "--importSecurityPatterns")) { break; }
    writeCommandLine("--importSecurityPatterns", appName);
    ImportSecurityPatternsCmd.execute(cpServer, appName);
    break;
```

Add help text to `HelpCmd.consoleWriteAll()`.

### Source URL

The command fetches the master list from:

```
https://raw.githubusercontent.com/contensive/Contensive5/main/etc/securityUrlPatterns.txt
```

This is the raw GitHub URL for the master list on the `main` branch.

### Import Logic

```
1. Fetch master list from GitHub raw URL
2. Parse into pattern records (matchTarget, pattern)
3. For each pattern:
   a. Skip if pattern already exists in aoSecurityUrlPatterns (case-insensitive match on pattern + matchTarget)
   b. Skip if matchTarget is "path" and pattern matches any entry in cclinkaliases.name
   c. Skip if matchTarget is "path" and pattern matches any remote method addon
      (ccaggregatefunctions where remoteMethod=1 and remoteAssetLink matches the pattern)
   d. Insert into aoSecurityUrlPatterns with active=1
4. Output summary: N new patterns imported, M skipped (duplicate), P skipped (link-alias), Q skipped (remote-method)
```

### Database Queries

**Check for existing pattern:**
```sql
SELECT COUNT(*) FROM aoSecurityUrlPatterns
WHERE LOWER(pattern) = @pattern AND LOWER(matchTarget) = @matchTarget
```

**Load link aliases for exclusion:**
```sql
SELECT name FROM cclinkaliases WHERE active=1
```

**Load remote methods for exclusion:**
```sql
SELECT remoteAssetLink FROM ccaggregatefunctions
WHERE active=1 AND remoteMethod=1 AND remoteAssetLink IS NOT NULL AND remoteAssetLink <> ''
```

**Insert pattern:**
```sql
INSERT INTO aoSecurityUrlPatterns (name, pattern, matchTarget, active, dateAdded, createdBy, modifiedBy, modifiedDate, ccGuid)
VALUES (@pattern, @pattern, @matchTarget, 1, @now, 0, 0, @now, @guid)
```

### Error Handling

- If the GitHub fetch fails, output an error and exit (no partial imports)
- If a database insert fails, log the error, skip that pattern, and continue with the remaining patterns
- If `appName` is empty, run against all configured apps (same pattern as `InstallCmd`)

## Part 3: Runtime Exclusion in PreRouteSecurityFilter

### Current Behavior

`loadPatternsFromDb` in [PreRouteSecurityFilter.cs](source/WebApi/PreRouteSecurityFilter.cs:246) loads all active patterns:

```sql
SELECT pattern, matchTarget FROM aoSecurityUrlPatterns WHERE active=1
```

### Required Change

Modify the pattern loading query to **exclude patterns that match link-alias entries or remote method addons**:

```sql
SELECT p.pattern, p.matchTarget
FROM aoSecurityUrlPatterns p
WHERE p.active = 1
  AND NOT EXISTS (
    SELECT 1 FROM cclinkaliases la
    WHERE la.active = 1
      AND p.matchTarget = 'path'
      AND LOWER(la.name) = LOWER(p.pattern)
  )
  AND NOT EXISTS (
    SELECT 1 FROM ccaggregatefunctions af
    WHERE af.active = 1
      AND af.remoteMethod = 1
      AND p.matchTarget = 'path'
      AND LOWER(af.remoteAssetLink) = LOWER(p.pattern)
  )
```

This ensures that if a new page is added with a link alias that conflicts with an existing security pattern, the pattern is automatically excluded from blocking at the next 5-minute refresh.

**Files to modify:**
- [source/WebApi/PreRouteSecurityFilter.cs](source/WebApi/PreRouteSecurityFilter.cs) — `loadPatternsFromDb` method
- [source/iisDefaultSite/PreRouteSecurityFilter.cs](source/iisDefaultSite/PreRouteSecurityFilter.cs) — same change (both files have identical logic)

## File Summary

| File | Action | Description |
|------|--------|-------------|
| `scripts/Process-IISLog.ps1` | **Create** | PowerShell log processor with Tier 1/2 detection |
| `etc/securityUrlPatterns.txt` | **Create** | Master pattern list (seeded with Tier 1 patterns) |
| `source/Cli/Views/ImportSecurityPatternsCmd.cs` | **Create** | cc.exe import command |
| `source/Cli/mainClass.cs` | **Modify** | Register new command in switch statement |
| `source/Cli/Views/HelpCmd.cs` | **Modify** | Add help text for new command |
| `source/WebApi/PreRouteSecurityFilter.cs` | **Modify** | Exclude link-alias and remote-method patterns at load time |
| `source/iisDefaultSite/PreRouteSecurityFilter.cs` | **Modify** | Same exclusion change |

## Testing

- **PowerShell script:** Test with a sample IIS log. Verify Tier 1 detection, Tier 2 association, static asset exclusion, and deduplication against existing master list.
- **cc.exe command:** Test against a local dev site. Verify duplicate skipping, link-alias exclusion, remote-method exclusion, and correct insertion.
- **Runtime exclusion:** Add a test pattern that matches a known link alias, verify it is not loaded by PreRouteSecurityFilter.
