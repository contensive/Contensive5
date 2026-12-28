# IIS Configuration

This is the one list of IIS settings a Contensive site needs, what sets each one, and whether it is checked automatically. Use it to audit a server.

If you change a value here, change `source/IisUtil/SiteAudit.cs` (the automatic check) and the code that sets it too.

## The automatic check

The Windows scheduled task **Contensive Server Diagnostics** runs `cc --serverdiagnostic` every 15 minutes as SYSTEM. For each enabled application it compares the IIS site to this list and saves the result in that site's own `ServerDiagnosticsStatus` site property. The aoStatus addon (`/status`) reads that property, so each site reports only its own problems.

- **Error**: the site does not work, or is likely to fail. `/status` returns an error.
- **Warning**: the site works, but a setting is not as expected. `/status` stays ok and lists the warning.
- The check only reports. It never changes IIS.
- `/status` returns an error if the last run is more than 2 hours old, because that means the task has stopped.
- `/status` shows the details only to administrators, or to everyone if the site property `Status Endpoint Detail` is on. Other visitors see a general message.
- On servers not marked as production, `/status` skips these results. Read the log instead: `C:\ProgramData\Contensive\Logs\ServerDiagnostic.log`.

To check now, run `cc --serverdiagnostic` as administrator and read the output. To check one site:

```
"C:\Program Files\Contensive\Cli\iisutil.exe" audit-site --name <site> --path <site folder> --files-url /<site>/files/ --files-path <files folder> --framework
```

Leave out `--framework` for .NET Core sites. No output means no problems.

## Server

| Setting | Expected | Set by | Checked |
|---|---|---|---|
| IIS with ASP.NET 4.8 (Web-Asp-Net45) | Installed, for framework sites | Manual | No |
| .NET Hosting Bundle (AspNetCoreModuleV2) | Installed, for .NET Core sites | Manual | No |
| URL Rewrite module | Installed | Manual | Warning, when a framework site's rules cannot be read |
| Application Initialization (Web-AppInit) | Installed | `cc --configure` | Warning |
| IP and Domain Restrictions (Web-IP-Security) | Installed | `install-core.ps1` | Warning |
| TLS 1.2 on, TLS 1.0 and 1.1 off | Yes | Manual | Error |
| Scheduled task Contensive Server Diagnostics | Every 15 minutes | `install-core.ps1` | Error, when the last run is over 2 hours old |

## App pool

The app pool has the same name as the site and the application.

| Setting | Framework site | .NET Core site | Set by | Checked |
|---|---|---|---|---|
| State | Started | Started | IIS | Error |
| .NET CLR version | v4.0 | No Managed Code | `cc -nf`, `cc -n` | Error |
| Enable 32-Bit Applications | True | False | `cc -nf`, `cc -n` | Error |
| Managed pipeline mode | Integrated | Integrated | `cc -nf`, `cc -n` | Error |
| Start Automatically | True | True | IIS default | Warning |
| Identity | ApplicationPoolIdentity | ApplicationPoolIdentity | IIS default | Warning, only if it is LocalSystem |
| Start Mode | AlwaysRunning | not set | `cc -nf` | Warning, framework only |
| Idle Time-out | 0 | not set | `cc -nf` | Warning, framework only |

## Site

| Setting | Expected | Set by | Checked |
|---|---|---|---|
| State | Started | IIS | Error |
| App pool of the root application | Same name as the site | `cc -nf`, `cc -n` | Warning |
| Physical path | The application's www folder (or its app folder, for a .NET Core site with one) | `cc -nf`, `cc -n` | Error if missing, warning if different |
| Http binding, port 80 | One for each domain of the application | `cc -nf`, `cc -n`, `cc --domain` for the primary domain | Error (domain bindings check) |
| Https binding, port 443 | One for each public domain, with a current certificate | win-acme | Warning if there is no https binding. Certificate dates are not checked |
| Virtual directory `/<appName>/files` | The application's files folder. Not used if files are on S3 | Site build and upgrade | Framework: error if missing, warning if different |
| Preload Enabled | True | `cc -nf` | Warning, framework only |
| `applicationInitialization`: `doAppInitAfterRestart` | True | `cc -nf` | Warning, framework only |
| `applicationInitialization`: page `/` | Present, with a host name that has an http binding | `cc -nf` | Warning, framework only |
| Directory browsing | Disabled | IIS default | Warning |

To set the preload values on an existing site, run `iisutil verify-preload --name <site> --domain <primary domain>` as administrator.

## Security

| Setting | Expected | Set by | Checked |
|---|---|---|---|
| Dynamic IP Restrictions, by request rate | On. Default 200 requests in 10,000 ms | `upgrade-full-core.ps1` | Warning if off. The limits can be tuned per site, so they are not checked |
| Dynamic IP Restrictions, by concurrent requests | On. Default 25 | `upgrade-full-core.ps1` | Warning if off |
| Dynamic IP Restrictions, logging only mode | Off | IIS default | Warning if on |
| Dynamic IP Restrictions, deny action | Abort | `upgrade-full-core.ps1` | No |
| Blocked IP list (`ipSecurity`) | Managed by the application. Do not edit by hand | `CP.Site.SyncIpBlocksToIIS` | No |

See [IIS Dynamic IP Restrictions](../plans/implemented/security-iis-dynamic-ip-restrictions-setup.md) for tuning, and for proxy mode behind a load balancer.

## Rewrite rules (framework sites)

`WebRewrite.config` is created from `WebRewrite-Sample.config` when the site is created. Upgrades replace the sample but never `WebRewrite.config`, so new rules have to be copied by hand.

| Rule | Expected | Checked |
|---|---|---|
| BlockPathTraversal | On | Warning |
| forward http to https | On once the site has a certificate. The sample ships with it off | Warning |
| forward http to https, condition that skips `IIS Application Initialization` | Present if preload is used. Without it IIS only loads the redirect | Warning |
| Redirect naked domains to www | Depends on the site | No |
| Remove trailing slash | On | No |

## Web.config (framework sites)

`Web.config` is replaced on every upgrade, so local changes are lost. Site settings go in `WebAppSettings.config` and `WebRewrite.config`. These values are not checked, because the upgrade resets them.

| Setting | Shipped value |
|---|---|
| Default document | default.aspx |
| Request filtering | Only listed file extensions are served, `Server` header removed, uploads up to 1 GB |
| Response headers | `X-Content-Type-Options: nosniff`, `Strict-Transport-Security` 1 year with subdomains, `Referrer-Policy: strict-origin-when-cross-origin`, `X-Powered-By` removed |
| Compression | Static and dynamic on |

## Defaults to change

These are set today, but are not what we want. They are recommendations and are not in the automatic check yet. Change the default first and then add the check, or every site will warn about a value that we ship.

### Error details shown to visitors

Shipped: `<customErrors mode="Off" />` and `<httpErrors errorMode="Detailed" />`. A visitor who causes an unhandled error can see the exception, stack trace and file paths.

Recommended: `customErrors mode="RemoteOnly"` and `httpErrors errorMode="DetailedLocalOnly"`. Visitors get a general page. Someone browsing on the server itself still sees the details, and errors are still logged.

Do first: Contensive returns its own "page not found" content with status 404 and does not set `Response.TrySkipIisCustomErrors`. Once `httpErrors` is not `Detailed`, IIS can replace that content with its own 404 page. Set `TrySkipIisCustomErrors` where the status is set, and test the 404, 401 and 403 pages from another computer.

### debug="true"

Shipped: `<compilation debug="true" ...>`. This is a setting for developers. ASP.NET compiles `.aspx` pages without optimization, uses more memory, and ignores `executionTimeout`, so a stuck request is never stopped. It does not affect the Contensive DLLs, which are already compiled.

Recommended: `debug="false"`. The shipped `executionTimeout` of 3600 seconds then takes effect, so a request running over an hour would be stopped.

### Folder access

Set by `NewAppCmd.setupDirectory`: Everyone has full control of the www, files, private and temp folders. Any account on the server, including the app pool of another site, can read and change them. The private folder is included.

Recommended access:

| Account | www | files | private | temp |
|---|---|---|---|---|
| SYSTEM (Task Service, scheduled task) | Full | Full | Full | Full |
| Administrators | Full | Full | Full | Full |
| `IIS AppPool\<appName>` | Modify | Modify | Modify | Modify |
| IUSR (anonymous requests for static files) | Read | Read | None | None |
| Everyone, Users, Authenticated Users | None | None | None | None |

- Removing Everyone is not enough. A data drive usually also gives Authenticated Users modify access and Users read access, which the folders inherit. Stop inheritance on each folder and then add only the accounts above.
- The app pool must exist before its account can be given access, so this has to run after the site is created.
- If the Task Service or the scheduled task runs as another account, give that account Full instead of relying on SYSTEM.
- Test on one site first: a page, an image, an upload, an addon install and an upgrade.

### Compression types listed twice

`Web.config` adds the compression type `text/*`, which IIS already has at server level. IIS reports a duplicate entry error when an administrator or script reads that section. Pages are still compressed. Recommended: remove the `httpCompression` block, or add `<clear />` before each list.
