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
| .NET CLR version | v4.0 | No Managed Code | `cc -nf`, `cc -n` | Error, or warning for .NET Core |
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

`Web.config` is replaced on every upgrade, so local changes are lost. Site settings go in `WebAppSettings.config` and `WebRewrite.config`.

| Setting | Shipped value | Checked |
|---|---|---|
| `compilation debug` | false. `true` is for developers: pages run without optimization, and a stuck request is never stopped | Warning |
| `compilation batch` | false, so the first request compiles only the page it needs | No |
| `customErrors mode` | RemoteOnly. Visitors get a general page, details show only when browsing on the server itself | Warning if Off |
| `httpErrors errorMode` | DetailedLocalOnly, for the same reason | Warning if Detailed |
| Default document | default.aspx | No |
| Request filtering | Only listed file extensions are served, `Server` header removed, uploads up to 1 GB | No |
| Response headers | `X-Content-Type-Options: nosniff`, `Strict-Transport-Security` 1 year with subdomains, `Referrer-Policy: strict-origin-when-cross-origin`, `X-Powered-By` removed | No |
| Compression | Static and dynamic on | No |

`default.aspx` and `SecurityCatchAll.aspx` set `Response.TrySkipIisCustomErrors`. Without it, IIS replaces Contensive's own 401, 403 and 404 content with the general IIS page. Any other page that returns its own error content has to set it too.

## Folder access

Checked: warning. `cc -nf` and `cc -n` limit the folders of a new site. Existing sites are not changed until you run the command below.

| Account | www | files | app (.NET Core) | private | temp |
|---|---|---|---|---|---|
| SYSTEM (Task Service, scheduled task) | Full | Full | Full | Full | Full |
| Administrators | Full | Full | Full | Full | Full |
| The site's app pool account, `IIS AppPool\<site>` by default | Modify | Modify | Modify | Modify | Modify |
| IUSR (IIS, reading static files for visitors) | Read | Read | Read | None | None |
| Everyone, Users, Authenticated Users, IIS_IUSRS, Domain Users | None | None | None | None | None |

The folders do not inherit access from the drive. Accounts given access by name, like a backup account, are kept. If the Contensive Task Service runs as another account, that account gets Full.

Run as administrator:

```
cc -a <site> --folderaccess check
cc -a <site> --folderaccess limit
cc -a <site> --folderaccess open
```

`check` changes nothing and reads every file. The automatic check reads every folder but not the files inside, because it runs every 15 minutes.

`open` undoes `limit`. Both stop before changing anything if another application uses the same folder, or if a folder is on a network share or too close to the root of a drive. `limit` also stops if:

- the private or temp folder contains www or files, because visitors would lose access
- an IIS site that runs as another account uses one of the folders, like a separate CDN site. Give that account access to the folder by name, then run `limit` again

Limit one site first, then test it before the others: a page, an image, an upload, saving a page, an addon install, an addon that creates PDFs or runs Chrome, and an upgrade.

- Only a program run as administrator can open or edit these files. Start the editor with "Run as administrator". If Windows Explorer offers to give you permanent access, it adds your account to the folder.
- A file moved from private or temp into files with Windows keeps its old permissions, so visitors may not be able to open it. Copy it instead, or run `limit` again.
- The Web Deploy package must not set permissions. It would reduce the app pool to read access on www. The project file turns this off, and `upgrade-full-core.ps1` skips it for older packages. If you import an older package in IIS Manager, run `limit` again.

## Defaults to change

These are set today, but are not what we want. They are recommendations and are not in the automatic check yet. Change the default first and then add the check, or every site will warn about a value that we ship.

### Compression types listed twice

`Web.config` adds the compression type `text/*`, which IIS already has at server level. IIS reports a duplicate entry error when an administrator or script reads that section. Pages are still compressed. Recommended: remove the `httpCompression` block, or add `<clear />` before each list.
