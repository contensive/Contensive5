# Consolidated Plan: Contensive 5 Cross-Platform Linux Migration

> **Replaces:** `dev-plan.md`, `migration-to-linux-core.md`, `migration-to-linux-core-windows-service.md`, `remove-framework-references.md`

## Goal

Run Contensive 5 on Linux to reduce hosting costs and improve performance on a minimal platform. The platform will target **.NET 10 LTS** with **Nginx** as the reverse proxy on both Windows and Linux, and **SQL Server** as the database on all platforms.

## Key Decisions

| Decision | Choice | Rationale |
|----------|--------|-----------|
| .NET version | **.NET 10 LTS** | Long-term support; avoids an extra upgrade cycle from .NET 9 STS |
| Processor target framework | **`net48;net10.0`** | `net10.0` gives access to modern APIs; `net48` retained for legacy Framework hosts |
| Application targets | **`net10.0`** | WebApi, CLI, TaskService all target plain `net10.0` (no `-windows` suffix) |
| VBScript/JScript addons | **Convert to C# DLLs** | Rewrite each scripting addon as an `AddonBaseClass` assembly. Preserves all functionality |
| Reverse proxy | **Nginx everywhere** | Replace IIS with Nginx on both Windows and Linux for uniform configuration |
| Database | **SQL Server everywhere** | SQL Server on Windows natively; SQL Server in Docker on Linux. T-SQL dependencies are deep (`DATEADD`, `GETDATE`, `NEWID`, `TOP`, `NOLOCK`, `CONVERT`) — abstracting the SQL dialect is out of scope |
| Legacy ASPX site | **Keep as-is, provide migration path** | Maintain `iisDefaultSite` for legacy Framework deployments. Phase 6 defines the upgrade path to WebApi |
| File permissions | **Platform abstraction** | Windows keeps NTFS ACLs; Linux uses POSIX `chmod`/`chown`. CLI commands detect platform and use the appropriate implementation |
| App name resolution | **Config + env var only** | Remove IIS server variable fallbacks (`APP_POOL_ID`, `SERVER_NAME`). Use `appsettings.json` or `CONTENSIVE_APPNAME` environment variable |

---

## Current State (What's Already Done)

These items from the earlier plans have been completed:

- [x] `UseWPF` removed from Processor.csproj and WebApi.csproj
- [x] `Microsoft.Win32.Primitives` package removed from Processor
- [x] `System.ServiceProcess.ServiceController` package removed from Processor
- [x] `Microsoft.Web.Administration` package removed from Processor (IIS management migrated to iisutil.exe)
- [x] Kernel32 `GetSystemTimePreciseAsFileTime` P/Invoke replaced with cross-platform alternative
- [x] IIS management code in `WebServerController.cs` gated with `RuntimeInformation.IsOSPlatform()` checks
- [x] `IISReset` removed; `CPUtilsBaseClass.IISReset()` marked `[Obsolete]`
- [x] `%comspec%` shell execution replaced with cross-platform shell invocation in `GenericController.cs`
- [x] Stubble.Core integrated alongside Nustache with a feature toggle in `MustacheController.cs`

### What Still Exists (Windows Blockers)

**Resolved in Phases 1–2:**

| Blocker | Location | Status |
|---------|----------|--------|
| `Microsoft.ClearScript` 7.5.0 | Processor.csproj | ~~Removed in Phase 1~~ |
| `Nustache.Core.dll` (local assembly) | Processor `Libs/` folder | ~~Removed in Phase 1~~ |
| `-windows` TFM suffix | All .NET 9 projects | ~~Changed in Phase 2~~ |
| `System.ServiceProcess` reference | ProcessorTests.csproj | ~~Removed in Phase 2~~ |
| Dead `using` imports | Several Processor files | ~~Removed in Phase 1~~ |

**Remaining blockers (discovered via codebase analysis):**

| Blocker | Location | Why It Blocks Linux | Phase |
|---------|----------|-------------------|-------|
| `AspNetCoreHostingModel InProcess` | WebApi.csproj | IIS-specific hosting model | 4 |
| `WindowsServices` package only | TaskService.csproj | No Linux systemd support | 3 |
| IIS server variables (`APP_POOL_ID`, `SERVER_NAME`) | WebApi/Program.cs | App name resolution fails without IIS | 4 |
| No CORS middleware | WebApi/Program.cs | Sites serving cross-origin APIs will break | 4 |
| No request extension filtering | WebApi static file middleware | IIS `requestFiltering` allowlist has no equivalent | 4 |
| `normalizeDosPath()` enforces backslash + drive letter | Processor/Controllers/FileController.cs | All file I/O fails on Linux paths | 5 |
| `localDataDriveLetter` config property | Processor/Models/Domain/ServerConfigModel.cs | Assumes Windows drive letters | 5 |
| Backslash path normalization in log paths | Processor/Controllers/LogFile/LogFilePathController.cs | Rejects Linux absolute paths starting with `/` | 5 |
| Windows reserved name checks (`CON`, `PRN`, etc.) | Processor/Controllers/LogFile/LogFilePathController.cs | Unnecessary on Linux, but harmless | 5 |
| `WindowsTempFileController` naming + `FileAttributes.Temporary` | WebApi + Processor | Misleading name; `FileAttributes.Temporary` is a no-op on Linux | 5 |
| Hardcoded `D:\Contensive\Logs` | Cli/NLog.config | NLog writes to nonexistent path on Linux | 5 |
| Hardcoded `C:\` and `D:\` drive checks | Cli/Views/ServerDiagnosticCmd.cs | Disk space checks fail on Linux | 5 |
| Windows Registry access (TLS protocol checks) | Cli/Views/ServerDiagnosticCmd.cs | `Microsoft.Win32.Registry` is Windows-only | 5 |
| Windows Registry access (service account lookup) | Cli/Views/FolderAccessCmd.cs | `Registry.LocalMachine.OpenSubKey()` fails on Linux | 5 |
| NTFS ACL management (`DirectorySecurity`, `FileSecurity`) | Cli/Controllers/SiteFolderAccess.cs | `System.Security.AccessControl` is Windows-only | 5 |
| Windows SIDs (IUSR, IIS_IUSRS, LocalSystem, etc.) | Cli/Controllers/SiteFolderAccess.cs | No equivalent identity model on Linux | 5 |
| `NTAccount` translation | Cli/Controllers/SiteFolderAccess.cs | Windows-only account name resolution | 5 |
| Active Directory domain group checks | Cli/Controllers/SiteFolderAccess.cs | `AccountDomainSid`, well-known RIDs are Windows-only | 5 |
| `Environment.UserDomainName` | Cli/Views/ServerDiagnosticCmd.cs | Returns machine name on Linux (no domain concept) | 5 |
| IIS-specific `iisutil.exe` calls (silent no-op on Linux) | Processor/Controllers/WebServerController.cs | Site/binding management features unavailable | 5 |
| SQL Server T-SQL syntax throughout | Processor/Addons/Housekeeping/*.cs, DbServerController.cs | Not a Linux blocker (SQL Server runs on Linux), but constrains DB choice | — |
| Build script is Windows batch only | scripts/build-core.cmd | Cannot build Linux artifacts from Linux | 5 |

---

## ~~Phase 1: Remove Windows-Only Dependencies from Processor~~ **DONE**

### Completed

- **1.1 Dead imports** — All Windows-only `using` statements removed (System.Windows.Input, Microsoft.Web.Administration, Microsoft.ClearScript.JavaScript)
- **1.2 Nustache → Stubble** — Stubble is now the sole Mustache renderer. Nustache code path, site-property toggle, and `Libs/Nustache.Core.dll` removed. `SetIgnoreCaseOnKeyLookup(true)` preserves backward compatibility.
- **1.3 VBScript/JScript addons converted** — All scripting addons across base and external collection repos converted to C# `AddonBaseClass` assemblies
- **1.4 ClearScript removed** — `Microsoft.ClearScript` package removed from Processor.csproj. `AddonScriptController.cs` and `MainCsvScriptCompatibilityClass` deleted. `AddonController.cs` now logs an error for any remaining scripting addons instead of executing them.
- **1.5 Nustache DLL removed** — `<Reference>` and `<None>` pack items removed from Processor.csproj

---

## ~~Phase 2: Change Target Frameworks~~ **DONE**

### Completed

- **2.1 Libraries** — Processor changed from `net48;net9.0-windows` to `net48;net10.0`. IisUtil ProjectReference decoupled (now built separately; DLL copied via conditional Content item that skips on Linux).
- **2.2 Applications** — WebApi, Cli, TaskService all changed to `net10.0` (no `-windows` suffix). IisUtil stays `net10.0-windows` (Windows-only by design).
- **2.3 Test projects** — ProcessorTests and ModelsTests changed to `net10.0`. `System.ServiceProcess` reference removed from ProcessorTests.
- **2.4 Build script** — `scripts/build-core.cmd` updated: all `net9.0-windows` references changed to `net10.0` / `net10.0-windows` as appropriate.
- **2.5 Build verification** — All projects build with 0 errors on `net10.0`. CLI shows expected CA1416 warnings for Windows-only APIs (`WindowsIdentity`, `SecurityIdentifier`) that will need platform guards in a future pass.

---

## Phase 3: Add Linux Service Support (TaskService)

### 3.1 Add Systemd NuGet Package

In `source/TaskService/TaskService.csproj`, add alongside the existing Windows package:
```xml
<PackageReference Include="Microsoft.Extensions.Hosting.WindowsServices" Version="10.0.0" />
<PackageReference Include="Microsoft.Extensions.Hosting.Systemd" Version="10.0.0" />
```

### 3.2 Update Program.cs

```csharp
Host.CreateDefaultBuilder(args)
    .UseWindowsService(options => {
        options.ServiceName = "Contensive Task Service";
    })
    .UseSystemd()  // no-op on Windows, active under systemd on Linux
    .ConfigureServices(services => {
        services.AddHostedService<ContensiveWorker>();
    });
```

Both calls are safe to have simultaneously — each is a no-op when not running on its respective platform.

### 3.3 Platform-Aware Process Spawning

In `TaskRunnerController.cs`, the out-of-process task execution spawns `cc.exe`. Make it platform-aware:

```csharp
string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "cc.exe" : "cc";
```

### 3.4 CLI Task Control on Linux

The `--taskrunner on/off` and `--taskscheduler on/off` commands currently use `ServiceController` (Windows-only). On Linux, shell out to `systemctl`:

```csharp
if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) {
    Process.Start("systemctl", "start contensive-task");
}
```

### 3.5 Create Systemd Unit File

Create `deploy/contensive-task.service`:

```ini
[Unit]
Description=Contensive Task Service
After=network.target
Wants=network-online.target

[Service]
Type=notify
ExecStart=/opt/contensive/taskservice/TaskService
WorkingDirectory=/opt/contensive/taskservice
Restart=always
RestartSec=10
WatchdogSec=60
User=contensive
Group=contensive
Environment=DOTNET_ENVIRONMENT=Production

# Hardening
NoNewPrivileges=true
ProtectSystem=strict
ProtectHome=true
ReadWritePaths=/opt/contensive /var/log/contensive

[Install]
WantedBy=multi-user.target
```

### 3.6 Create Diagnostics Timer

Replace Windows Task Scheduler with a systemd timer for `cc --serverdiagnostic`:

`deploy/contensive-diagnostics.timer`:
```ini
[Unit]
Description=Contensive Server Diagnostics Timer

[Timer]
OnCalendar=*-*-* 02:00:00
Persistent=true

[Install]
WantedBy=timers.target
```

`deploy/contensive-diagnostics.service`:
```ini
[Unit]
Description=Contensive Server Diagnostics

[Service]
Type=oneshot
ExecStart=/opt/contensive/cli/cc --serverdiagnostic
User=contensive
Group=contensive
```

---

## Phase 4: Migrate Web Server to Nginx + Harden WebApi for Cross-Platform

### 4.1 Remove IIS-Specific Settings from WebApi

In `source/WebApi/WebApi.csproj`, remove:
```xml
<AspNetCoreHostingModel>InProcess</AspNetCoreHostingModel>
```

### 4.2 Fix App Name Resolution (Remove IIS Server Variable Dependency)

`Program.cs` currently resolves the app name in this priority order:
1. `appsettings.json` `Contensive:AppName`
2. `APP_POOL_ID` server variable (IIS-only)
3. `SERVER_NAME` server variable (IIS-only, request-time fallback)
4. `CONTENSIVE_APPNAME` environment variable

**Change:** Remove the `APP_POOL_ID` and `SERVER_NAME` fallbacks entirely. The resolution order becomes:
1. `appsettings.json` `Contensive:AppName`
2. `CONTENSIVE_APPNAME` environment variable

For IIS backward compatibility, the install/upgrade scripts on Windows can set `Contensive:AppName` in `appsettings.json` to the app pool name during deployment.

### 4.3 Configure Kestrel

In `Program.cs`, configure Kestrel to listen on a local port (e.g., `http://127.0.0.1:5000`). External traffic goes through Nginx.

### 4.4 Enable Forwarded Headers Middleware

Behind Nginx, the app receives requests from `127.0.0.1`. ASP.NET Core needs `UseForwardedHeaders()` to restore the real client IP from `X-Forwarded-For`:

```csharp
app.UseForwardedHeaders(new ForwardedHeadersOptions {
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
});
```

This is critical because `PreRouteSecurityFilter` uses the client IP for abuse detection and blocking. Without forwarded headers, all requests appear to come from `127.0.0.1` and abuse detection is blind.

**Note:** The `AbuseDetect_TrustForwardedFor` site property already exists in `PreRouteSecurityFilter.cs` — it must be enabled for sites behind a reverse proxy.

### 4.5 Add CORS Middleware

The iisDefaultSite handles CORS programmatically in `default.aspx` with an AppSettings fallback. The WebApi has no equivalent. Sites that serve API endpoints consumed by other domains will break.

Add CORS middleware in `Program.cs` configured from site properties or `appsettings.json`:

```csharp
builder.Services.AddCors(options => {
    options.AddDefaultPolicy(policy => {
        // Configured per-site from Contensive site properties
    });
});
// ...
app.UseCors();
```

### 4.6 Add Request Extension Filtering

The iisDefaultSite's `web.config` uses IIS `requestFiltering` with a `fileExtensions` allowlist. The WebApi's `UseStaticFiles()` middleware serves anything in the webroot without filtering.

Add middleware that rejects requests for disallowed static file extensions (`.config`, `.cs`, `.dll`, `.mdf`, etc.) before they reach `UseStaticFiles()`.

### 4.7 Align Cookie Handling

The iisDefaultSite writes `Set-Cookie` headers manually with RFC 1123 date formatting and explicit `Max-Age`. The WebApi uses ASP.NET Core `CookieOptions` with `SameSite=Strict`. During migration, verify that:

- Cookie `Domain` and `Path` attributes match between old and new
- `SameSite` behavior is compatible (Framework site had no SameSite; Core defaults to `Strict`)
- Session cookies (`ccVisitorId`, `ccVisitId`) survive the switchover

A mismatch in any of these will log out all users during migration.

### 4.8 Nginx Configuration (Both Platforms)

**Per-site config template:**
```nginx
server {
    listen 80;
    server_name example.com www.example.com;
    return 301 https://$host$request_uri;
}

server {
    listen 443 ssl;
    server_name example.com www.example.com;

    ssl_certificate     /path/to/fullchain.pem;
    ssl_certificate_key /path/to/privkey.pem;

    gzip on;
    gzip_proxied any;
    gzip_types text/plain text/css application/json application/javascript text/xml application/xml application/xml+rss text/javascript;
    gzip_min_length 256;

    location / {
        proxy_pass http://127.0.0.1:5000;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection keep-alive;
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_cache_bypass $http_upgrade;
    }
}
```

### 4.9 Windows: Install Nginx

1. Download Windows build from nginx.org
2. Install as a service using WinSW or NSSM
3. Place per-site configs in `C:\nginx\conf\sites-enabled\`
4. TLS certificates managed manually or via win-acme

### 4.10 Linux: Install Nginx

```bash
sudo apt update && sudo apt install nginx    # Ubuntu/Debian
sudo certbot --nginx -d example.com          # Let's Encrypt TLS
```

Place per-site configs in `/etc/nginx/sites-available/`, symlink to `sites-enabled/`.

### 4.11 Decommission IIS (Windows Migration)

For existing Windows sites migrating from IIS:
1. Install Nginx and configure the site
2. Stop the IIS site and application pool
3. Verify Nginx serves traffic correctly
4. Remove the IIS site/app pool

---

## Phase 5: Cross-Platform File Paths, CLI, and Infrastructure

This is the largest phase. The codebase has deep assumptions about Windows file paths, Windows identity/permissions, and Windows registry throughout the Processor and CLI.

### 5.1 Linux Installation Paths

| Component | Windows Path | Linux Path |
|-----------|-------------|------------|
| CLI | `C:\Program Files\Contensive\Cli\` | `/opt/contensive/cli/` |
| TaskService | `C:\Program Files\Contensive\TaskService\` | `/opt/contensive/taskservice/` |
| WebApi | `C:\Program Files\Contensive\WebApi\` | `/opt/contensive/webapi/` |
| App data | `{drive}:\Contensive\` | `/opt/contensive/data/` |
| Logs | `D:\Contensive\Logs\` | `/var/log/contensive/` |
| Config | `C:\ProgramData\Contensive\` | `/etc/contensive/` |

### 5.2 Fix `FileController.normalizeDosPath()` (Critical)

**File:** `source/Processor/Controllers/FileController.cs`

The `localAbsRootPath` property requires a drive-letter root and `normalizeDosPath()` forces backslash separators. This is the single most impactful change because every file read/write in the platform flows through `FileController`.

**Change:** Replace `normalizeDosPath()` with a platform-aware `normalizePath()` that:
- On Windows: keeps current behavior (backslash, drive-letter root)
- On Linux: uses forward slash, validates that the path starts with `/`
- Both: uses `Path.DirectorySeparatorChar` for new path construction

### 5.3 Fix `LogFilePathController` Path Handling

**File:** `source/Processor/Controllers/LogFile/LogFilePathController.cs`

Currently rejects paths starting with `/` (line 110) and replaces all `/` with `\` (line 98). Windows reserved device name checks (`CON`, `PRN`, `AUX`, `NUL`, `COM0-9`, `LPT0-9`) are harmless on Linux but unnecessary.

**Change:**
- Make the rooted-path check platform-aware (allow `/` root on Linux)
- Use `Path.DirectorySeparatorChar` instead of hardcoded `\`
- Gate the Windows reserved name check behind `RuntimeInformation.IsOSPlatform(OSPlatform.Windows)`

### 5.4 Remove `localDataDriveLetter` from Config Model

**File:** `source/Processor/Models/Domain/ServerConfigModel.cs`

The `localDataDriveLetter` property assumes Windows drive letters. The `programFilesPath` property comment says "full dos path to the contensive program file installation."

**Change:**
- Replace `localDataDriveLetter` with a `localDataPath` property that holds the full path (e.g., `D:\Contensive\` on Windows, `/opt/contensive/data/` on Linux)
- Provide a migration path: if `localDataDriveLetter` is set in an existing `config.json`, convert it to `localDataPath` on first read (append `:\Contensive\`)
- Update all code that reads `localDataDriveLetter` to use the new property

### 5.5 Rename and Fix `WindowsTempFileController`

**Files:** `source/WebApi/WindowsTempFileController.cs`, `source/Processor/Controllers/WindowsTempFileController.cs`

**Change:**
- Rename to `TempFileController` (the class and both files)
- Remove `FileAttributes.Temporary` flag (no-op on Linux, Windows-only optimization)
- `Path.GetTempFileName()` already works cross-platform; no logic change needed

### 5.6 Fix NLog Configuration

**File:** `source/Cli/NLog.config`

Currently hardcodes `D:\Contensive\Logs`.

**Change:** Use an environment variable or platform-detected default:
```xml
<variable name="LogDirectory" value="${environment:CONTENSIVE_LOG_DIR:whenEmpty=${basedir}/logs}" />
```

### 5.7 Fix CLI Diagnostic Drive Checks

**File:** `source/Cli/Views/ServerDiagnosticCmd.cs`

Hardcoded `Directory.Exists(@"c:\")`, `new DriveInfo("c")`, `new DriveInfo("d")`.

**Change:** On Linux, use `DriveInfo.GetDrives()` to find mounted filesystems and report disk space for the data partition (the mount containing `/opt/contensive/`). Gate the `C:\`/`D:\` checks behind a Windows platform check.

### 5.8 Replace Windows Registry Access (CLI)

**Files:**
- `source/Cli/Views/ServerDiagnosticCmd.cs` — reads TLS protocol settings from `HKLM\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols\...`
- `source/Cli/Views/FolderAccessCmd.cs` — reads Task Service account from registry

**Change:**
- **TLS diagnostics:** On Linux, read TLS configuration from OpenSSL config (`/etc/ssl/openssl.cnf`) or report the .NET runtime's supported protocols via `SslStream.SupportedProtocols` / `AppContext` switches. Gate registry access behind Windows platform check.
- **Service account lookup:** On Linux, the service runs as the `contensive` user (defined in the systemd unit file). Read the user from `/etc/systemd/system/contensive-task.service` or default to `contensive`. Gate registry access behind Windows platform check.

### 5.9 Replace NTFS ACL Management with POSIX Permissions (CLI)

**File:** `source/Cli/Controllers/SiteFolderAccess.cs` (entire file)

This is a substantial rewrite. The file uses `DirectorySecurity`, `FileSecurity`, `SecurityIdentifier`, `NTAccount`, and Windows SIDs (`S-1-5-17` IUSR, `S-1-5-32-568` IIS_IUSRS, `LocalSystemSid`, `BuiltinAdministratorsSid`) to manage folder permissions.

**Change:** Create a platform abstraction:
- Extract an interface (e.g., `ISiteFolderAccess`) with methods like `limit()`, `getUnwantedAccounts()`, `canModify()`
- **Windows implementation:** Current code, unchanged
- **Linux implementation:** Uses `chmod`/`chown` via `Process.Start()` or the Mono.Posix.NETStandard package for POSIX file permissions. The `contensive` user and group replace IIS identity concepts. `limit()` becomes `chmod 750` + `chown contensive:contensive`. `getUnwantedAccounts()` checks for world-readable permissions.

**Files also affected:**
- `source/Cli/Views/FolderAccessCmd.cs` — imports `System.Security.AccessControl`, `System.Security.Principal`
- `source/Cli/Views/NewAppCmd.cs` — same imports, uses SID structures for new site folder setup

### 5.10 Update `Environment.SpecialFolder` and Domain References

**File:** `source/Cli/Views/ServerDiagnosticCmd.cs`

- `Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)` → returns `/usr/share` on Linux (not useful). Use config-driven path or `/etc/contensive/`.
- `Environment.UserDomainName` → returns machine name on Linux (acceptable for display, but label it differently).
- `Environment.MachineName` → cross-platform, no change needed.

### 5.11 Gate IisUtil References in Processor

**File:** `source/Processor/Controllers/WebServerController.cs`

Already gated behind `RuntimeInformation.IsOSPlatform(OSPlatform.Windows)` checks, but the no-op behavior means these features silently disappear on Linux:
- Site/binding verification
- App pool recycling
- IP blocking at the web server level
- Preload configuration

**Decision needed:** For the initial Linux release, the no-op behavior is acceptable. Future work could add Nginx configuration management via the CLI (e.g., `cc --verify-nginx-site`), but this is out of scope for this plan.

### 5.12 Linux Build and Publish Script

**Current state:** `scripts/build-core.cmd` is an 816-line Windows batch file that uses `MSBuild.exe`, hardcoded `C:\Deployments\` paths, PowerShell for zipping, and generates an IIS `web.config`.

Create `scripts/build-linux.sh`:
```bash
#!/bin/bash
set -euo pipefail

VERSION=$(date +"%y.%-m.%-d.$(($(date +%s) % 86400 / 2))")
OUTPUT="/opt/contensive/deploy/${VERSION}"

dotnet publish source/WebApi/WebApi.csproj -c Release -r linux-x64 --self-contained false -o "${OUTPUT}/webapi"
dotnet publish source/Cli/Cli.csproj -c Release -r linux-x64 --self-contained false -o "${OUTPUT}/cli"
dotnet publish source/TaskService/TaskService.csproj -c Release -r linux-x64 --self-contained false -o "${OUTPUT}/taskservice"

# Package
cp deploy/contensive-task.service "${OUTPUT}/"
cp deploy/contensive-diagnostics.* "${OUTPUT}/"
cp scripts/install-linux.sh "${OUTPUT}/"
tar -czf "${OUTPUT}/contensive-${VERSION}.tar.gz" -C "${OUTPUT}" .
```

Also update `scripts/build-core.cmd` to skip IIS `web.config` generation and Framework site build when building WebApi-only packages.

### 5.13 Docker Support

Create a `Dockerfile` for containerized deployment:
```dockerfile
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /opt/contensive/webapi
COPY publish/ .
ENTRYPOINT ["dotnet", "WebApi.dll"]
```

SQL Server runs as a sibling container (via docker-compose or the `cc --configure` Docker integration from the docker-auto-install plan).

### 5.14 Linux Install Script

Create `scripts/install-linux.sh` that:
1. Creates the `contensive` user and group
2. Creates directory structure (`/opt/contensive/{webapi,cli,taskservice,data}`, `/var/log/contensive/`, `/etc/contensive/`)
3. Copies binaries to their locations
4. Sets POSIX permissions (`chown -R contensive:contensive`, `chmod 750`)
5. Installs systemd unit files to `/etc/systemd/system/`
6. Runs `systemctl daemon-reload`
7. Enables and starts services

---

## Phase 6: IIS Framework Site → WebApi Migration Path

This phase defines the upgrade path for existing sites running on `iisDefaultSite` (.NET Framework 4.8 / IIS). This can be performed on a Windows server before or independently of the Linux move.

### 6.1 Configuration Migration Tool

Create a CLI command (`cc --migrate-to-webapi`) or standalone script that:

1. **Reads the existing `web.config` / `WebAppSettings.config`** and extracts:
   - Connection strings
   - SMTP settings
   - Custom app settings
   - CORS origins (if configured via AppSettings)
   - File extension filtering rules
2. **Writes `appsettings.json`** for the WebApi with the translated settings
3. **Sets `Contensive:AppName`** in `appsettings.json` to the IIS app pool name (replacing the `APP_POOL_ID` server variable dependency)

### 6.2 File Path Conversion

Existing sites store Windows paths in the database (site properties) and in `config.json`:
- `localWwwPath` (e.g., `D:\inetpub\mysite\www\`)
- `localFilesPath` (e.g., `D:\contensive\mysite\files\`)
- `localPrivatePath` (e.g., `D:\contensive\mysite\private\`)
- `localTempPath`, `programFilesPath`, `localDataDriveLetter`

**For Windows-to-Windows migration** (IIS → WebApi on same server): paths stay the same, only the hosting model changes.

**For Windows-to-Linux migration:** paths must be converted. The `cc --migrate-to-webapi` command should accept a `--target-platform linux` flag that rewrites paths:
- `D:\contensive\mysite\files\` → `/opt/contensive/data/mysite/files/`
- `D:\inetpub\mysite\www\` → `/opt/contensive/data/mysite/www/`

### 6.3 Cookie Domain/Path Audit

Before switching, audit the site's cookie configuration:
- Compare `Set-Cookie` headers from the Framework site vs. the WebApi
- Verify that `Domain`, `Path`, `SameSite`, `Secure`, and `HttpOnly` attributes match
- If the Framework site did not set `SameSite` (common for older sites), test whether `SameSite=Strict` (the WebApi default) breaks any third-party integrations or iframes
- Consider a transitional period with `SameSite=Lax` if needed

### 6.4 Reverse Proxy Cutover Procedure

1. Deploy the WebApi alongside the existing IIS Framework site (different port)
2. Configure Nginx to proxy to the WebApi on the new port
3. Test thoroughly with Nginx pointing at the WebApi
4. Update DNS or the load balancer to point at Nginx instead of IIS
5. Monitor for session/cookie issues, missing CORS headers, blocked file extensions
6. Once stable, stop the IIS site and remove the app pool
7. Uninstall the Framework site files

### 6.5 Rollback Plan

If issues are found after cutover:
1. Re-enable the IIS site and app pool
2. Point DNS/load balancer back to IIS
3. The database is shared — no data migration needed in either direction
4. Investigate and fix the issue in the WebApi, then retry

---

## Phase 7: Verification and Testing

### 7.1 Build Verification

```bash
# Cross-platform build (all projects)
dotnet build -f net10.0

# Linux-specific publish
dotnet publish -c Release -r linux-x64 --self-contained false

# Windows-specific publish
dotnet publish -c Release -r win-x64 --self-contained false

# Run tests
dotnet test -f net10.0
```

### 7.2 Linux End-to-End Test

1. Deploy to a Linux VM or Docker container
2. Start TaskService via systemd
3. Start WebApi behind Nginx
4. Verify:
   - Page loads and routing (home page, admin panel, addon pages)
   - Static file serving (baseassets from webroot, CDN files from `localFilesPath`)
   - Admin login (cookie creation, session persistence)
   - Addon execution (C# DLL addons, remote methods)
   - Task scheduling (5-second timer, aggregate functions)
   - File upload and download (temp file creation on Linux `/tmp`)
   - Log file creation (NLog writing to `/var/log/contensive/`)
   - `PreRouteSecurityFilter` abuse detection (verify real client IP via forwarded headers)
5. Run `cc -a appName -u` to verify database upgrade on Linux
6. Run `cc --status` and `cc --serverdiagnostic` to verify CLI diagnostics work without registry/NTFS calls

### 7.3 Cross-Platform Path Tests

Create integration tests that verify:
- `FileController` accepts Linux absolute paths (`/opt/contensive/...`)
- `LogFilePathController` accepts Linux paths and rejects dangerous traversal
- `ServerConfigModel` serializes/deserializes with `localDataPath` (new) and migrates `localDataDriveLetter` (old)
- `TempFileController` (renamed) creates and deletes temp files on both platforms

### 7.4 IIS-to-WebApi Migration Test

1. Stand up a test site on the iisDefaultSite (Framework)
2. Run `cc --migrate-to-webapi` to generate WebApi configuration
3. Deploy the WebApi alongside the IIS site
4. Verify identical behavior: page output, cookies, file serving, admin login
5. Cut over to the WebApi via Nginx
6. Verify no session loss, no missing CORS headers, no blocked extensions

### 7.5 Windows Regression Test

Verify that the same binaries still work on Windows:
1. WebApi behind Nginx (new path)
2. TaskService as a Windows Service
3. CLI operations (`cc --configure`, `cc -n`, `cc -a appName -u`)
4. NTFS folder permissions (`cc --folderaccess`) still work on Windows
5. Server diagnostics (`cc --serverdiagnostic`) still read registry on Windows

---

## Phase Summary and Dependencies

```
Phase 1: Remove Windows Dependencies ✅ DONE
  └── ClearScript, Nustache, dead imports, VBScript addons

Phase 2: Change Target Frameworks ✅ DONE
  └── All projects on net10.0, build verified

Phase 3: Linux Service Support (depends on Phase 2)
  ├── 3.1–3.2 Add Systemd package + dual host builder
  ├── 3.3–3.4 Platform-aware process spawning + CLI task control
  └── 3.5–3.6 Systemd unit files + diagnostics timer

Phase 4: Nginx + WebApi Hardening (can start in parallel with Phase 3)
  ├── 4.1     Remove InProcess hosting model
  ├── 4.2     Fix app name resolution (remove IIS server variables)
  ├── 4.3–4.4 Configure Kestrel + forwarded headers
  ├── 4.5–4.6 Add CORS middleware + request extension filtering
  ├── 4.7     Align cookie handling (SameSite, Domain, Path)
  ├── 4.8     Nginx config templates
  └── 4.9–4.11 Platform deployment + IIS decommission

Phase 5: Cross-Platform Paths, CLI, Infrastructure (depends on Phases 2–4)
  ├── 5.2     FileController.normalizeDosPath() → cross-platform
  ├── 5.3     LogFilePathController path handling
  ├── 5.4     ServerConfigModel: localDataDriveLetter → localDataPath
  ├── 5.5     Rename WindowsTempFileController → TempFileController
  ├── 5.6     NLog config: environment-variable log path
  ├── 5.7     CLI diagnostic drive checks → cross-platform
  ├── 5.8     Replace Windows Registry access in CLI
  ├── 5.9     Replace NTFS ACLs with POSIX permissions (SiteFolderAccess)
  ├── 5.10    Environment.SpecialFolder + domain references
  ├── 5.11    Verify IisUtil no-op behavior on Linux is acceptable
  ├── 5.12    Linux build script (build-linux.sh)
  ├── 5.13    Docker support
  └── 5.14    Linux install script

Phase 6: IIS → WebApi Migration Path (can start in parallel with Phase 5)
  ├── 6.1     Configuration migration tool (web.config → appsettings.json)
  ├── 6.2     File path conversion (Windows → Linux paths)
  ├── 6.3     Cookie domain/path audit
  ├── 6.4     Reverse proxy cutover procedure
  └── 6.5     Rollback plan

Phase 7: Verification and Testing (depends on all prior phases)
  ├── 7.1     Build verification (both platforms)
  ├── 7.2     Linux E2E test (expanded)
  ├── 7.3     Cross-platform path unit/integration tests
  ├── 7.4     IIS-to-WebApi migration test
  └── 7.5     Windows regression test
```

### Parallelism Opportunities

- **Phase 3 and Phase 4** are independent and can be worked in parallel
- **Phase 5 and Phase 6** can overlap — Phase 6 (migration tooling) depends on Phase 4 (WebApi hardening) but not on Phase 5 (path fixes), and vice versa
- Within **Phase 5**, steps 5.2–5.6 (Processor path work) are independent of 5.7–5.10 (CLI work) and can be parallelized

---

## Linux Deployment Architecture (Target State)

```
Linux Host (Docker / systemd / Cloud VM)
  ├── Nginx (reverse proxy, TLS, compression, IP blocking)
  │     └── proxy_pass http://127.0.0.1:5000
  │
  ├── Kestrel (ASP.NET Core application server)
  │     └── WebApi.dll (net10.0)
  │           ├── UseStaticFiles() — baseassets
  │           ├── UseStaticFiles(CDN) — /appname/files/
  │           └── MapFallback → executeManagedRoute()
  │                 └── Processor.dll (Contensive engine, net10.0)
  │
  ├── TaskService (systemd managed)
  │     └── ContensiveWorker
  │           ├── TaskSchedulerController (5s timer)
  │           ├── TaskRunnerController (5s timer)
  │           └── MQTTSubscriptionService (30s timer)
  │
  ├── CLI (/opt/contensive/cli/cc)
  │
  └── SQL Server (Docker container or remote instance)
```

---

## Out of Scope (Future Work)

- **PostgreSQL support** — Not included in this plan. SQL Server is used on all platforms. The codebase has deep T-SQL dependencies (`DATEADD`, `GETDATE`, `NEWID`, `CONVERT`, `TOP`, `WITH (NOLOCK)`, `ROW_NUMBER() OVER (PARTITION BY ...)`) in housekeeping, session management, and schema operations. Abstracting the SQL dialect is a separate, large project.
- **Legacy ASPX site (iisDefaultSite)** — Kept as-is for legacy Windows/IIS Framework deployments. Not ported. Phase 6 provides the migration path off of it.
- **Nginx management from CLI** — On Linux, the WebServerController's IIS management features (binding verification, app pool recycling, preload configuration) become no-ops. Future work could add `cc --verify-nginx-site` to generate/validate Nginx configs, but this is not required for the initial Linux release.
- **Active Directory / Windows domain integration on Linux** — The CLI's folder access commands use AD domain group membership checks. On Linux, these are replaced with simple POSIX user/group checks. No LDAP/AD integration is planned.
- **WebApi P2 improvements** — Response headers, binary/stream responses, health check endpoint, authentication middleware. These are independent of the Linux migration.
- **.NET 10 → future version upgrades** — .NET 10 is LTS; next upgrade deferred.
- **Non-interactive `cc --configure`** — Phase 2 of the docker-auto-install plan. Independent of Linux migration.

---

## Service Management Quick Reference

| Operation | Windows (Nginx) | Linux (systemd) |
|-----------|----------------|-----------------|
| Start web server | `nssm start nginx` | `systemctl start nginx` |
| Start task service | `sc start "Contensive Task Service"` | `systemctl start contensive-task` |
| Stop task service | `sc stop "Contensive Task Service"` | `systemctl stop contensive-task` |
| View task service logs | Event Viewer | `journalctl -u contensive-task` |
| Run diagnostics | Windows Task Scheduler | `systemctl start contensive-diagnostics` |
| Upgrade database | `cc -a appName -u` | `cc -a appName -u` |
| Server status | `cc --status` | `cc --status` |

---

## Key Files Reference

### Project Files
| File | Purpose | Phase |
|------|---------|-------|
| `source/Processor/Processor.csproj` | Processor library — multi-target `net48;net10.0` | 2 ✅ |
| `source/WebApi/WebApi.csproj` | Web application host — remove `InProcess` hosting | 4 |
| `source/TaskService/TaskService.csproj` | Background task service — add Systemd package | 3 |
| `source/Cli/Cli.csproj` | Command-line tool | 2 ✅ |
| `source/IisUtil/IisUtil.csproj` | IIS management — stays `net10.0-windows`, Windows-only | — |

### Processor (Phase 5 — Cross-Platform Paths)
| File | Purpose | Phase |
|------|---------|-------|
| `source/Processor/Controllers/FileController.cs` | `normalizeDosPath()` → cross-platform path handling | 5.2 |
| `source/Processor/Controllers/LogFile/LogFilePathController.cs` | Log path validation — backslash + root-path checks | 5.3 |
| `source/Processor/Models/Domain/ServerConfigModel.cs` | `localDataDriveLetter` → `localDataPath` migration | 5.4 |
| `source/Processor/Controllers/WindowsTempFileController.cs` | Rename to `TempFileController`, remove Windows flag | 5.5 |
| `source/Processor/Controllers/WebServerController.cs` | IIS management — already gated, verify no-op on Linux | 5.11 |
| `source/Processor/Controllers/DbController.cs` | SQL Server via `Microsoft.Data.SqlClient` (no change, works on Linux) | — |
| `source/Processor/Controllers/DbServerController.cs` | `CREATE DATABASE`, error codes — SQL Server specific (no change) | — |
| `source/Processor/Addons/Housekeeping/*.cs` | T-SQL functions throughout — SQL Server specific (no change) | — |

### WebApi (Phase 4 — Hardening)
| File | Purpose | Phase |
|------|---------|-------|
| `source/WebApi/Program.cs` | Startup — app name resolution, forwarded headers, CORS, Kestrel | 4 |
| `source/WebApi/PreRouteSecurityFilter.cs` | Abuse detection — depends on real client IP from forwarded headers | 4.4 |
| `source/WebApi/ConfigurationClass.cs` | ASP.NET Core HttpContext → Contensive HttpContextModel conversion | 4 |
| `source/WebApi/WindowsTempFileController.cs` | Rename to `TempFileController` | 5.5 |
| `source/WebApi/appsettings.json` | Configuration — `AppName`, `WebRootPath`, `Urls` | 4.2 |

### CLI (Phase 5 — Windows API Replacement)
| File | Purpose | Phase |
|------|---------|-------|
| `source/Cli/Views/ServerDiagnosticCmd.cs` | Registry, drive letters, `Environment.UserDomainName` | 5.7, 5.8, 5.10 |
| `source/Cli/Views/FolderAccessCmd.cs` | Registry (service account), NTFS ACLs | 5.8, 5.9 |
| `source/Cli/Controllers/SiteFolderAccess.cs` | NTFS ACL management → POSIX permissions | 5.9 |
| `source/Cli/Views/NewAppCmd.cs` | Windows SIDs for new site folders | 5.9 |
| `source/Cli/Views/ConfigureCmd.cs` | IIS preload feature check (Windows-gated) | 5.11 |
| `source/Cli/NLog.config` | Hardcoded `D:\Contensive\Logs` | 5.6 |

### TaskService (Phase 3 — Systemd)
| File | Purpose | Phase |
|------|---------|-------|
| `source/TaskService/Program.cs` | Service host — add `.UseSystemd()` | 3.2 |
| `source/TaskService/ContensiveWorker.cs` | Background worker — cross-platform, no changes | — |

### Deployment (New Files)
| File | Purpose | Phase |
|------|---------|-------|
| `deploy/contensive-task.service` | Systemd unit file for TaskService (new) | 3.5 |
| `deploy/contensive-diagnostics.timer` | Systemd diagnostics timer (new) | 3.6 |
| `deploy/contensive-diagnostics.service` | Systemd diagnostics oneshot service (new) | 3.6 |
| `scripts/build-linux.sh` | Linux build + package script (new) | 5.12 |
| `scripts/install-linux.sh` | Linux install script (new) | 5.14 |
| `scripts/build-core.cmd` | Existing Windows build script — update to skip Framework artifacts | 5.12 |

### Migration (Phase 6)
| File | Purpose | Phase |
|------|---------|-------|
| `source/iisDefaultSite/Web.config` | Source config for migration tool to read | 6.1 |
| `source/iisDefaultSite/Global.asax.cs` | Reference for error handling + CORS parity | 4.5, 4.6 |
