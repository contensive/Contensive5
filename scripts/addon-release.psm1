#Requires -Version 5.1
<#
.SYNOPSIS
    Contensive addon release: one addon repo, one release, run from the repo's own scripts\release.ps1.

.DESCRIPTION
    Host: Contensive5\scripts\addon-release.psm1. Each addon repo has a thin wrapper
    (scripts\release.ps1) that passes its own settings to Invoke-AddonRelease. There is no shared
    monthly cycle, no release-manifest.yml and no repo-catalog.yml: a release belongs to one repo,
    and its state lives in <repo>\.release\current.json (git-ignored).

    Steps, in order:
      preflight  clean working tree, git fetch, tools present, e2e settings ok
      merge      merge origin/dev into main (no push). Skipped for a hotfix
      packages   update Contensive NuGet packages (only with -UpdatePackages)
      build      scripts\build.ps1, then record version, zip path and SHA-256
      test       dotnet test on the repo's test projects
      e2e        deploy the recorded zip to the test site and run the Playwright suite
      publish    gate check, then upload to the Addon Collection Library after a y/N question
      record     releases\<version>.json, commit "Release <version>", tag, push after a y/N question

    The e2e step and the publish gate behave exactly as they did in release-runner.ps1.
    Secret values are never printed or stored. The deploy token is kept out of the process environment.
    Instructions: docs/addon-release.md
#>

$script:ModuleRoot = $PSScriptRoot
$script:ReleaseDir = Join-Path $PSScriptRoot 'release'

# Shared modules: zip finder + library upload, and the test-site deploy call
Import-Module (Join-Path $PSScriptRoot 'deploy-to-addon-library.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'build-addon-collection.psm1') -Force

# One canonical step order
$script:StepOrder = @('preflight', 'merge', 'packages', 'build', 'test', 'e2e', 'publish', 'record')

# The settings of the repo being released (set by Invoke-AddonRelease)
$script:Cfg = $null

# ===========================================================================
# Small helpers
# ===========================================================================
function Invoke-GitCommand {
    <#
    .SYNOPSIS
        Runs a git command with stderr suppressed so PowerShell 5.1 doesn't
        treat informational messages (e.g., "Already on 'main'") as errors.
        Returns stdout. Sets $LASTEXITCODE.
    #>
    param([string[]]$Arguments)
    $prevPref = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & git @Arguments 2>$null
        return $output
    } finally {
        $ErrorActionPreference = $prevPref
    }
}

function Invoke-RepoGit {
    <#
    .SYNOPSIS
        Invoke-GitCommand in the repo being released. Sets $LASTEXITCODE.
    #>
    param([string[]]$Arguments)
    return (Invoke-GitCommand -Arguments (@('-C', $script:Cfg.RepoPath) + $Arguments))
}

function Read-YesNo {
    param([string]$Question)
    $answer = Read-Host "$Question (y/N)"
    return ($answer -and $answer.Trim().ToLower() -eq 'y')
}

function ConvertTo-PlainHashtable {
    <#
    .SYNOPSIS
        Turns the PSCustomObject tree from ConvertFrom-Json into hashtables and arrays
        (Windows PowerShell 5.1 has no ConvertFrom-Json -AsHashtable).
    #>
    param($Node)
    if ($null -eq $Node) { return $null }
    if ($Node -is [System.Management.Automation.PSCustomObject]) {
        $table = @{}
        foreach ($p in $Node.PSObject.Properties) { $table[$p.Name] = ConvertTo-PlainHashtable -Node $p.Value }
        return $table
    }
    if ($Node -is [System.Collections.IDictionary]) {
        $table = @{}
        foreach ($k in $Node.Keys) { $table["$k"] = ConvertTo-PlainHashtable -Node $Node[$k] }
        return $table
    }
    if ($Node -is [System.Collections.IEnumerable] -and $Node -isnot [string]) {
        $list = @()
        foreach ($item in $Node) { $list += , (ConvertTo-PlainHashtable -Node $item) }
        return , $list
    }
    return $Node
}

$script:e2eDocLocal = 'C:\Git\Contensive5\docs\e2e-setup.md'
$script:e2eDocUrl = 'https://github.com/contensive/Contensive5/blob/main/docs/e2e-setup.md'

function Get-E2EEnvFilePath {
    <#
    .SYNOPSIS
        Full path of the secrets file: %LOCALAPPDATA%\contensive\e2e.env. Returns '' when
        LOCALAPPDATA is not set (not Windows).
    #>
    if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) { return '' }
    return (Join-Path $env:LOCALAPPDATA 'contensive\e2e.env')
}

function Test-E2EPlaceholderValue {
    <#
    .SYNOPSIS
        True when a value is empty or still a template placeholder (<...>, changeme).
    #>
    param([string]$Value)
    if ([string]::IsNullOrWhiteSpace($Value)) { return $true }
    $v = $Value.Trim()
    if ($v -match '^<.*>$') { return $true }
    if ($v -ieq 'changeme' -or $v -ieq 'change-me' -or $v -ieq 'change_me') { return $true }
    return $false
}

function Read-E2EEnvFile {
    <#
    .SYNOPSIS
        Parses an e2e.env file (KEY=VALUE lines, # comments, optional quotes) into a hashtable.
        Returns an empty hashtable when the file is missing. Values stay in memory; callers never print them.
    #>
    param([string]$Path)
    $values = @{}
    if ([string]::IsNullOrEmpty($Path) -or -not (Test-Path $Path)) { return $values }
    foreach ($rawLine in (Get-Content $Path)) {
        $entry = $rawLine.Trim()
        if (-not $entry -or $entry.StartsWith('#')) { continue }
        $eqIndex = $entry.IndexOf('=')
        if ($eqIndex -lt 1) { continue }
        $key = $entry.Substring(0, $eqIndex).Trim()
        $value = $entry.Substring($eqIndex + 1).Trim()
        if ($value.Length -ge 2) {
            $first = $value.Substring(0, 1)
            $last = $value.Substring($value.Length - 1, 1)
            if (($first -eq '"' -and $last -eq '"') -or ($first -eq "'" -and $last -eq "'")) {
                $value = $value.Substring(1, $value.Length - 2)
            }
        }
        $values[$key] = $value
    }
    return $values
}

function Get-E2ESettingsReport {
    <#
    .SYNOPSIS
        Checks every e2e setting and returns one row per key: name, required, status, source, length.
        status is OK, MISSING, PLACEHOLDER, INVALID or NOT SET (optional keys only).
        source is 'environment variable', 'e2e.env' or ''. Values are never returned, only their length.
        -TokenValue: the deploy token the caller already resolved (the e2e step hides it from the process environment).
    #>
    param(
        [string]$TokenValue = '',
        [switch]$UseTokenValue
    )
    $fileValues = Read-E2EEnvFile -Path (Get-E2EEnvFilePath)
    $defs = @(
        @{ name = 'E2E_BASE_URL';            required = $true },
        @{ name = 'E2E_ADMIN_USER';          required = $true },
        @{ name = 'E2E_ADMIN_PASSWORD';      required = $true },
        @{ name = 'E2E_CUSTOMER_PASSWORD';   required = $true },
        @{ name = 'CONTENSIVE_TEST_TOKEN';   required = $true },
        @{ name = 'E2E_TEST_EMAIL_TO';       required = $false },
        @{ name = 'E2E_ALLOWED_HOSTS';       required = $false },
        @{ name = 'E2E_AUTHNET_LOGIN_ID';    required = $false },
        @{ name = 'E2E_AUTHNET_TRANSACTION_KEY'; required = $false },
        @{ name = 'E2E_STRIPE_SECRET_KEY';   required = $false },
        @{ name = 'E2E_STRIPE_WEBHOOK_SECRET'; required = $false }
    )
    # effective value + source per key: a real environment variable wins over the file
    $effective = @{}
    $sources = @{}
    foreach ($d in $defs) {
        $n = $d.name
        $fromEnv = [Environment]::GetEnvironmentVariable($n, 'Process')
        if ($n -eq 'CONTENSIVE_TEST_TOKEN' -and $UseTokenValue) { $fromEnv = $TokenValue }
        if (-not [string]::IsNullOrEmpty($fromEnv)) {
            $effective[$n] = $fromEnv
            $sources[$n] = 'environment variable'
        } elseif ($fileValues.ContainsKey($n) -and -not [string]::IsNullOrEmpty($fileValues[$n])) {
            $effective[$n] = $fileValues[$n]
            $sources[$n] = 'e2e.env'
        } else {
            $effective[$n] = ''
            $sources[$n] = ''
        }
    }
    $allowed = @('test.sitefpo.com')
    if (-not (Test-E2EPlaceholderValue $effective['E2E_ALLOWED_HOSTS'])) {
        $allowed = @($effective['E2E_ALLOWED_HOSTS'].Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    }
    $rows = @()
    foreach ($d in $defs) {
        $n = $d.name
        $v = $effective[$n]
        $status = 'OK'
        $detail = ''
        if ([string]::IsNullOrEmpty($v)) {
            if ($d.required) { $status = 'MISSING' } else { $status = 'NOT SET' }
        } elseif (Test-E2EPlaceholderValue $v) {
            $status = 'PLACEHOLDER'
        } elseif ($n -eq 'E2E_BASE_URL') {
            $uri = $null
            if (-not [Uri]::TryCreate($v.Trim(), [UriKind]::Absolute, [ref]$uri)) {
                $status = 'INVALID'; $detail = 'not a valid absolute URL'
            } elseif ($uri.Scheme -ne 'https') {
                $status = 'INVALID'; $detail = 'must be https'
            } else {
                $hostAllowed = $false
                foreach ($h in $allowed) { if ($uri.Host -ieq $h) { $hostAllowed = $true } }
                if (-not $hostAllowed) {
                    $status = 'INVALID'; $detail = "host '$($uri.Host)' is not allowed (allowed: $($allowed -join ', '))"
                }
            }
        } elseif ($n -eq 'E2E_STRIPE_SECRET_KEY' -and $v.Trim() -notmatch '^(sk|rk)_test_') {
            $status = 'INVALID'; $detail = 'must be a Stripe TEST key (sk_test_ or rk_test_)'
        }
        $length = 0
        if ($status -eq 'OK' -or $status -eq 'INVALID') { $length = $v.Trim().Length }
        $rows += @{ name = $n; required = $d.required; status = $status; source = $sources[$n]; length = $length; detail = $detail }
    }
    return $rows
}

function Write-E2EKeyChecklist {
    <#
    .SYNOPSIS
        Numbered "where does each value come from" list, shared by -SetupE2E and the setup-incomplete block.
    #>
    Write-Host "  Where each value comes from:"
    Write-Host "    1. E2E_BASE_URL            https://test.sitefpo.com"
    Write-Host "    2. E2E_ADMIN_USER / E2E_ADMIN_PASSWORD"
    Write-Host "                               the 'e2e-admin' account on the test site. Lost? In test.sitefpo.com"
    Write-Host "                               admin > People, create a new user with developer/admin rights."
    Write-Host "    3. E2E_CUSTOMER_PASSWORD   make up any new password (the suite creates the TEST-E2E customers with it)."
    Write-Host "    4. CONTENSIVE_TEST_TOKEN   the bearer token for https://test.sitefpo.com/installCollection"
    Write-Host "                               (the same token build-deploy-remote.cmd asks for; a long-lived one is best)."
    Write-Host "                               Only this release machine needs it."
    Write-Host "    5. Optional: E2E_TEST_EMAIL_TO (a mailbox Jay reads) and the gateway sandbox keys."
}

function Write-E2ESetupBlock {
    <#
    .SYNOPSIS
        The clear "e2e setup incomplete" instruction block. Names, paths and commands only; never a value.
    #>
    param([string[]]$Problems)
    $file = Get-E2EEnvFilePath
    $fileText = $file
    $exists = $false
    if ($file) { $exists = Test-Path $file } else { $fileText = '(LOCALAPPDATA is not set on this machine)' }
    $existsText = 'does NOT exist yet'
    if ($exists) { $existsText = 'exists' }
    Write-Host ""
    Write-Host ("=" * 70) -ForegroundColor Red
    Write-Host "  E2E SETUP INCOMPLETE - nothing was deployed or changed" -ForegroundColor Red
    Write-Host ("=" * 70) -ForegroundColor Red
    Write-Host "  What is wrong:"
    foreach ($p in $Problems) { Write-Host "    - $p" -ForegroundColor Yellow }
    Write-Host ""
    Write-Host "  The settings come from environment variables, or from this file:"
    Write-Host "    $fileText  ($existsText)"
    Write-Host "  (%LOCALAPPDATA% is usually C:\Users\<you>\AppData\Local. The file is outside git on purpose.)"
    Write-Host ""
    Write-Host "  How to fix it:"
    Write-Host "    1. Create or edit the file:   scripts\release.cmd -SetupE2E" -ForegroundColor Cyan
    Write-Host "    2. Fill in the values (see the list below), save, close Notepad."
    Write-Host "    3. Verify (prints names only):  scripts\release.cmd -CheckE2E" -ForegroundColor Cyan
    Write-Host "    4. Run the step again."
    Write-Host ""
    Write-E2EKeyChecklist
    Write-Host ""
    Write-Host "  Full instructions: $($script:e2eDocLocal)"
    Write-Host "                     $($script:e2eDocUrl)"
    Write-Host ("=" * 70) -ForegroundColor Red
    Write-Host ""
}

function Invoke-E2ESetupCommand {
    <#
    .SYNOPSIS
        -SetupE2E: creates %LOCALAPPDATA%\contensive\e2e.env from e2e.env.template when it is missing
        (never overwrites), opens it in Notepad and prints the checklist.
    #>
    $file = Get-E2EEnvFilePath
    if (-not $file) {
        Write-Host "  LOCALAPPDATA is not set, so there is no place for e2e.env on this machine." -ForegroundColor Yellow
        Write-Host "  Set the settings as environment variables with the same names instead."
        Write-Host "  Full instructions: $($script:e2eDocLocal)"
        Write-Host "                     $($script:e2eDocUrl)"
        return
    }
    $template = Join-Path $script:ReleaseDir 'e2e.env.template'
    if (-not (Test-Path $template)) { throw "Template not found: $template" }
    $dir = Split-Path -Parent $file
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    Write-Host ""
    if (Test-Path $file) {
        Write-Host "  e2e.env already exists, it was NOT changed:" -ForegroundColor Green
        Write-Host "    $file"
    } else {
        Copy-Item -Path $template -Destination $file
        Write-Host "  Created e2e.env from the template:" -ForegroundColor Green
        Write-Host "    $file"
    }
    Write-Host ""
    Write-E2EKeyChecklist
    Write-Host ""
    Write-Host "  Next:"
    Write-Host "    - Replace every <...> placeholder in the file, save, close Notepad."
    Write-Host "    - Then run:  scripts\release.cmd -CheckE2E"
    Write-Host "  Full instructions: $($script:e2eDocLocal)"
    Write-Host "                     $($script:e2eDocUrl)"
    Write-Host ""
    $notepad = Get-Command notepad.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($notepad) {
        try { Start-Process -FilePath $notepad.Source -ArgumentList "`"$file`"" } catch { Write-Host "  Could not open Notepad; open the file by hand." -ForegroundColor Yellow }
    } else {
        Write-Host "  Notepad not found; open the file in any editor." -ForegroundColor Yellow
    }
}

function Invoke-E2ECheckCommand {
    <#
    .SYNOPSIS
        -CheckE2E: validates the e2e settings and tools without deploying or running anything.
        Prints names, sources, statuses and masked lengths only. Returns 0 (all required OK) or 1.
    #>
    $file = Get-E2EEnvFilePath
    Write-Host ""
    Write-Host "E2E setup check" -ForegroundColor Cyan
    Write-Host ("-" * 50)
    if ($file) {
        $fileState = 'NOT FOUND'
        if (Test-Path $file) { $fileState = 'found' }
        Write-Host "  Settings file: $file ($fileState)"
    } else {
        Write-Host "  Settings file: (LOCALAPPDATA is not set; environment variables only)"
    }
    Write-Host "  Precedence: environment variable > e2e.env"
    Write-Host ""
    $rows = @(Get-E2ESettingsReport)
    $bad = @()
    foreach ($r in $rows) {
        $kind = 'optional'
        if ($r.required) { $kind = 'required' }
        $color = 'Green'
        if ($r.status -ne 'OK') {
            if ($r.required -or $r.status -eq 'INVALID' -or $r.status -eq 'PLACEHOLDER') { $color = 'Red' } else { $color = 'DarkGray' }
        }
        $line = "  {0,-30} {1,-9} {2,-12}" -f $r.name, $kind, $r.status
        if ($r.source) { $line = "$line from $($r.source)" }
        if ($r.status -eq 'OK') { $line = "$line, value hidden ($($r.length) characters)" }
        if ($r.detail) { $line = "$line - $($r.detail)" }
        Write-Host $line -ForegroundColor $color
        if ($r.status -eq 'INVALID' -or $r.status -eq 'PLACEHOLDER' -or ($r.required -and $r.status -ne 'OK')) { $bad += "$($r.name) ($($r.status))" }
    }
    Write-Host ""
    foreach ($tool in @('node.exe', 'npm.cmd', 'npx.cmd')) {
        $cmd = Get-Command $tool -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($cmd) {
            Write-Host ("  {0,-30} found" -f $tool) -ForegroundColor Green
        } else {
            Write-Host ("  {0,-30} NOT FOUND on PATH (install Node.js LTS 18 or later)" -f $tool) -ForegroundColor Red
            $bad += "$tool (not found)"
        }
    }
    Write-Host ""
    if ($bad.Count -eq 0) {
        Write-Host "  RESULT: OK - the e2e step has everything it needs." -ForegroundColor Green
        Write-Host ""
        return 0
    }
    Write-Host "  RESULT: NOT READY - $($bad -join ', ')" -ForegroundColor Red
    Write-Host "  Fix: scripts\release.cmd -SetupE2E   then   scripts\release.cmd -CheckE2E"
    Write-Host "  Full instructions: $($script:e2eDocLocal)"
    Write-Host "                     $($script:e2eDocUrl)"
    Write-Host ""
    return 1
}

function Import-E2EEnvironment {
    <#
    .SYNOPSIS
        Loads %LOCALAPPDATA%\contensive\e2e.env (KEY=VALUE lines) into the process
        environment. Real environment variables win: a key is only set when the
        process variable is empty. Placeholder values (<...>, changeme) count as not set.
        Never prints a value.
        CONTENSIVE_TEST_TOKEN is the exception: it is NOT put in the process
        environment (child processes such as npm and Playwright would inherit it).
        It is returned so the caller can pass it to the deploy call only.
    .OUTPUTS
        Hashtable: setKeys (the keys it set, so the caller can remove them) and token.
    #>
    $setKeys = @()
    $token = ''
    $envFile = Get-E2EEnvFilePath
    if ($envFile -and (Test-Path $envFile)) {
        $fileValues = Read-E2EEnvFile -Path $envFile
        foreach ($key in $fileValues.Keys) {
            $value = $fileValues[$key]
            if (Test-E2EPlaceholderValue $value) { continue }
            if ($key -eq 'CONTENSIVE_TEST_TOKEN') {
                $token = $value
                continue
            }
            if ([string]::IsNullOrEmpty([Environment]::GetEnvironmentVariable($key, 'Process'))) {
                [Environment]::SetEnvironmentVariable($key, $value, 'Process')
                $setKeys += $key
            }
        }
        Write-Host "  Loaded $($setKeys.Count) e2e settings from $envFile" -ForegroundColor DarkGray
    }
    return @{ setKeys = $setKeys; token = $token }
}

function Test-E2EEnvironment {
    <#
    .SYNOPSIS
        Throws if a required e2e setting is missing, still a placeholder, or invalid (E2E_BASE_URL not https
        or not an allowed host). Before throwing it prints the full setup-instruction block.
        Messages carry names only, never values. The deploy token is passed in (it is not in the process environment).
    #>
    param([string]$Token)

    $rows = @(Get-E2ESettingsReport -TokenValue $Token -UseTokenValue)
    $problems = @()
    $names = @()
    foreach ($r in $rows) {
        $isProblem = ($r.required -and $r.status -ne 'OK') -or $r.status -eq 'INVALID' -or $r.status -eq 'PLACEHOLDER'
        if (-not $isProblem) { continue }
        $names += $r.name
        $text = "$($r.name): $($r.status)"
        if ($r.detail) { $text = "$text - $($r.detail)" }
        $problems += $text
    }
    if ($problems.Count -gt 0) {
        Write-E2ESetupBlock -Problems $problems
        throw "e2e setup incomplete: $($names -join ', '); run -CheckE2E"
    }
}

# Variables the e2e step sets, clears or hides for child processes. Their values from before the
# run are restored afterwards.
$script:e2eManagedEnvNames = @('E2E_LOCK_ACTION', 'E2E_RUN_ID', 'E2E_RUN_OWNER', 'E2E_EXPECTED_VERSION', 'CI', 'CONTENSIVE_TEST_TOKEN')

function Get-E2EEnvironmentSnapshot {
    $snapshot = @{}
    foreach ($n in $script:e2eManagedEnvNames) {
        $snapshot[$n] = [Environment]::GetEnvironmentVariable($n, 'Process')
    }
    return $snapshot
}

function Remove-E2EEnvironment {
    param([string[]]$Keys, [hashtable]$Previous)
    $names = @($script:e2eManagedEnvNames)
    if ($Keys) { $names += $Keys }
    foreach ($n in $names) {
        $old = $null
        if ($Previous -and $Previous.ContainsKey($n)) { $old = $Previous[$n] }
        if ([string]::IsNullOrEmpty($old)) { $old = $null }
        [Environment]::SetEnvironmentVariable($n, $old, 'Process')
    }
}

function Resolve-E2ETool {
    <#
    .SYNOPSIS
        Full path of a Node tool, resolved as npm.cmd / npx.cmd / node.exe so that
        Windows PowerShell 5.1 never picks the .ps1 shims (blocked by a restricted
        execution policy).
    #>
    param([string]$Name)
    $cmd = Get-Command $Name -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $cmd) {
        throw "$Name not found on PATH. Install Node.js LTS (18 or later) on the release machine."
    }
    return $cmd.Source
}

function Invoke-E2ELockPhase {
    <#
    .SYNOPSIS
        Runs only the site-lock Playwright project: Action is acquire or release.
        Returns the process exit code. Must be called with the e2e folder as the
        current directory.
    #>
    param([string]$NpxPath, [ValidateSet('acquire', 'release')][string]$Action)
    $env:E2E_LOCK_ACTION = $Action
    try {
        & $NpxPath playwright test --project=site-lock --reporter=list | Out-Host
        return $LASTEXITCODE
    } finally {
        Remove-Item Env:\E2E_LOCK_ACTION -ErrorAction SilentlyContinue
    }
}

function Get-E2EExpectedVersion {
    <#
    .SYNOPSIS
        The collection version a build produced, taken from the name of the folder
        that holds the zip (build-addon-collection.psm1 writes
        <DeploymentRoot>\<version>\<Collection>.zip, version e.g. 26.11.6.30150 or
        26.11.6.30150-branch-name). Returns '' when the folder is not a version.
    #>
    param([System.IO.FileInfo]$Zip)
    $folder = $Zip.Directory.Name
    if ($folder -match '^\d+\.\d+\.\d+\.\d+(-[A-Za-z0-9-]+)?$') { return $folder }
    return ''
}

function Test-InstallResponseSuccess {
    <#
    .SYNOPSIS
        /installCollection answers HTTP 200 with {"success":true|false,"message":...}
        and installs synchronously. True only when the body says success is true.
    #>
    param([string]$Body)
    if ([string]::IsNullOrWhiteSpace($Body)) { return $false }
    $parsed = $null
    try { $parsed = $Body | ConvertFrom-Json } catch { return $false }
    if (-not $parsed) { return $false }
    $prop = $parsed.PSObject.Properties['success']
    if (-not $prop) { return $false }
    return ($prop.Value -eq $true)
}

function Get-PlaywrightProjectNames {
    <#
    .SYNOPSIS
        Distinct project names that appear in a Playwright JSON report
        (suites -> specs -> tests -> projectName, suites nest).
    #>
    param($Node)
    $names = @()
    if (-not $Node) { return $names }
    foreach ($spec in @($Node.specs)) {
        if (-not $spec) { continue }
        foreach ($t in @($spec.tests)) {
            if ($t -and $t.projectName) { $names += "$($t.projectName)" }
        }
    }
    foreach ($child in @($Node.suites)) {
        if ($child) { $names += @(Get-PlaywrightProjectNames -Node $child) }
    }
    return @($names | Sort-Object -Unique)
}

function Read-JsonFileOrNull {
    param([string]$Path)
    if (-not (Test-Path $Path)) { return $null }
    $text = Get-Content $Path -Raw
    if ([string]::IsNullOrWhiteSpace($text)) { return $null }
    try {
        return ($text | ConvertFrom-Json)
    } catch {
        # Windows PowerShell 5.1 ConvertFrom-Json fails on documents over about 2 MB
        # (a failing run with many attachments). Fall back to a serializer with no limit.
        try {
            Add-Type -AssemblyName System.Web.Extensions -ErrorAction Stop
            $serializer = New-Object System.Web.Script.Serialization.JavaScriptSerializer
            $serializer.MaxJsonLength = [int]::MaxValue
            $serializer.RecursionLimit = 200
            return $serializer.DeserializeObject($text)
        } catch {
            return $null
        }
    }
}


# ===========================================================================
# State: <repo>\.release\current.json
# ===========================================================================
function Get-StatePath {
    return (Join-Path (Join-Path $script:Cfg.RepoPath '.release') 'current.json')
}

function New-StepRecord {
    param([string]$Status = 'pending', [string]$Notes = '')
    return @{ status = $Status; timestamp = ''; notes = $Notes }
}

function Get-TestProjects {
    $searchRoot = $script:Cfg.RepoPath
    if ($script:Cfg.SolutionPath -and (Test-Path $script:Cfg.SolutionPath)) {
        $searchRoot = Split-Path -Parent $script:Cfg.SolutionPath
    }
    return @(Get-ChildItem -Path $searchRoot -Filter '*Test*.csproj' -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '[\\/]node_modules[\\/]' })
}

function New-ReleaseState {
    param([string]$Kind = 'release', [string]$Branch = '')
    $steps = @{}
    foreach ($n in $script:StepOrder) { $steps[$n] = New-StepRecord }
    if (@(Get-TestProjects).Count -eq 0) { $steps['test'] = New-StepRecord -Status 'skipped' -Notes 'no test project' }
    if (-not $script:Cfg.E2EPath) { $steps['e2e'] = New-StepRecord -Status 'skipped' -Notes 'no e2e suite' }
    if ($Kind -eq 'hotfix') {
        $steps['merge'] = New-StepRecord -Status 'skipped' -Notes 'hotfix: branch built directly'
        $steps['packages'] = New-StepRecord -Status 'skipped' -Notes "hotfix: uses the branch's package references"
    }
    return @{
        repo         = $script:Cfg.Name
        collection   = $script:Cfg.CollectionName
        kind         = $Kind
        branch       = $Branch
        created      = (Get-Date -Format 'yyyy-MM-ddTHH:mm:ss')
        commit       = ''
        version      = ''
        zip_path     = ''
        zip_sha256   = ''
        steps        = $steps
    }
}

function Read-ReleaseState {
    $path = Get-StatePath
    if (-not (Test-Path $path)) { return $null }
    $obj = Read-JsonFileOrNull -Path $path
    if (-not $obj) { throw "Release state file is unreadable: $path (delete it or run with -New)" }
    $state = ConvertTo-PlainHashtable -Node $obj
    if ($state -isnot [hashtable] -or $state.steps -isnot [hashtable]) { throw "Release state file is not valid: $path" }
    # steps added in a later version of this script
    foreach ($n in $script:StepOrder) {
        if (-not $state.steps.ContainsKey($n)) { $state.steps[$n] = New-StepRecord }
    }
    return $state
}

function Save-ReleaseState {
    param([hashtable]$State)
    $path = Get-StatePath
    $dir = Split-Path -Parent $path
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    ($State | ConvertTo-Json -Depth 8) | Set-Content -Path $path -Encoding UTF8
}

function Test-ReleaseInProgress {
    param($State)
    if (-not $State) { return $false }
    if ($State.steps['record'].status -eq 'done') { return $false }
    foreach ($n in $script:StepOrder) {
        $s = $State.steps[$n].status
        if ($s -eq 'done' -or $s -eq 'failed') { return $true }
    }
    return $false
}

function Reset-ArtifactFields {
    param([hashtable]$State)
    $State.zip_path = ''
    $State.zip_sha256 = ''
    $State.version = ''
}

# ===========================================================================
# Dashboard
# ===========================================================================
function Show-ReleaseStatus {
    param($State)
    Write-Host ""
    if (-not $State) {
        Write-Host "$($script:Cfg.Name): no release in progress. Run scripts\release.cmd to start one." -ForegroundColor Cyan
    } else {
        $title = "$($script:Cfg.Name) release"
        if ($State.kind -eq 'hotfix') { $title = "$($script:Cfg.Name) hotfix $($State.branch)" }
        Write-Host $title -ForegroundColor Cyan
        if ($State.version) { Write-Host "  Version: $($State.version)" }
        if ($State.commit) { Write-Host "  Commit:  $($State.commit)" }
        if ($State.zip_path) { Write-Host "  Zip:     $($State.zip_path)" }
        if ($State.zip_sha256) { Write-Host "  SHA-256: $($State.zip_sha256)" }
        Write-Host ("-" * 70)
        foreach ($n in $script:StepOrder) {
            $s = $State.steps[$n]
            $color = 'Gray'
            switch ($s.status) {
                'done'    { $color = 'Green' }
                'failed'  { $color = 'Red' }
                'skipped' { $color = 'DarkGray' }
                'blocked' { $color = 'Magenta' }
            }
            $line = "  {0,-10} {1,-8}" -f $n, $s.status
            if ($s.timestamp) { $line = "$line $($s.timestamp)" }
            Write-Host $line -ForegroundColor $color
            if ($s.notes) { Write-Host "             $($s.notes)" -ForegroundColor DarkGray }
            if ($n -eq 'test' -and $s.results) { Write-Host "             tests: $($s.results)" -ForegroundColor DarkGray }
            if ($n -eq 'e2e') {
                if ($s.results) { Write-Host "             e2e: $($s.results)" -ForegroundColor DarkGray }
                if ($s.report) { Write-Host "             e2e report: $($s.report)" -ForegroundColor DarkGray }
                if ($s.override_reason) {
                    Write-Host "             OVERRIDE by $($s.override_user) at $($s.override_time): $($s.override_reason)" -ForegroundColor Yellow
                }
            }
        }
    }
    $releasesDir = Join-Path $script:Cfg.RepoPath 'releases'
    $records = @()
    if (Test-Path $releasesDir) {
        $records = @(Get-ChildItem -Path $releasesDir -Filter '*.json' -File -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 5)
    }
    Write-Host ""
    Write-Host "  Recent releases (releases\*.json):" -ForegroundColor Cyan
    if ($records.Count -eq 0) {
        Write-Host "    none"
    }
    foreach ($r in $records) {
        $rec = Read-JsonFileOrNull -Path $r.FullName
        if ($rec) {
            $line = "    $($rec.version)  $($rec.published)  commit $($rec.commit)"
            if ($rec.override_reason) { $line = "$line  (e2e override: $($rec.override_reason))" }
            Write-Host $line
        } else {
            Write-Host "    $($r.Name) (unreadable)"
        }
    }
    Write-Host ""
}

# ===========================================================================
# Publish gate (rules unchanged from release-runner.ps1)
# ===========================================================================
function Test-PublishGate {
    <#
    .SYNOPSIS
        Publish precondition: e2e is done or skipped (the step order already requires that).
        The zip publish would upload must be the zip e2e tested (SHA-256), unless the e2e step
        was overridden. A skip is only legitimate for a repo with no e2e suite.
    #>
    param([hashtable]$State)

    $e2e = $State.steps['e2e']
    if ($e2e.status -eq 'skipped') {
        if ($e2e.override_reason) {
            Write-Host "  Publishing $($script:Cfg.Name) with e2e skipped by OVERRIDE: $($e2e.override_reason)" -ForegroundColor Yellow
            return
        }
        if ($script:Cfg.E2EPath) {
            throw "e2e is skipped for $($script:Cfg.Name) but it has an e2e suite ($($script:Cfg.E2EPath)). Run the e2e step, or mark it with -Mark skipped -Step e2e -Reason '<why>'."
        }
        return
    }
    if ($e2e.override_reason) {
        Write-Host "  Publishing $($script:Cfg.Name) with e2e OVERRIDE: $($e2e.override_reason)" -ForegroundColor Yellow
        return
    }
    # done with no hash and no override has no legitimate path (-Mark done needs -Reason; a
    # real run always records the hash). It means a hand-edited state file: refuse.
    if (-not $e2e.artifact_sha256) {
        throw "e2e is marked done but has no recorded artifact hash; re-run e2e (scripts\release.cmd -Mark pending -Step e2e; scripts\release.cmd -Step e2e) or mark it with -Reason."
    }

    $nowHash = ''
    if ($State.zip_path -and (Test-Path $State.zip_path)) {
        $nowHash = (Get-FileHash -Path $State.zip_path -Algorithm SHA256).Hash
    }
    # the zip the library upload will pick must be the recorded one too
    $uploadZip = Find-CollectionZip -DeploymentPath $script:Cfg.DeploymentRoot
    $uploadHash = (Get-FileHash -Path $uploadZip.FullName -Algorithm SHA256).Hash
    if ($nowHash -ne $e2e.artifact_sha256 -or $uploadHash -ne $e2e.artifact_sha256) {
        throw "Collection zip changed since e2e tested it (tested $($e2e.artifact_sha256), now $nowHash, upload would use $uploadHash). Re-test with: scripts\release.cmd -Mark pending -Step e2e; scripts\release.cmd -Step e2e"
    }
}

# ===========================================================================
# Step handlers. Each returns 'skipped', 'pending' or nothing (done); a throw means failed.
# ===========================================================================
function Invoke-StepPreflight {
    param([hashtable]$State)
    $repoPath = $script:Cfg.RepoPath

    if (-not (Test-Path $repoPath)) { throw "Repo path not found: $repoPath" }
    foreach ($tool in @('git', 'dotnet')) {
        if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool not found on PATH." }
    }
    # .release\ is ours (git-ignored on current branches; excluded here for older hotfix branches)
    $dirty = Invoke-RepoGit -Arguments @('status', '--porcelain', '--', '.', ':(exclude).release')
    if ($dirty) { throw "Working tree not clean in $repoPath. Commit or stash first." }
    Invoke-RepoGit -Arguments @('fetch', 'origin') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git fetch origin failed in $repoPath" }

    if ($script:Cfg.E2EPath) {
        $nodeExe = Resolve-E2ETool -Name 'node.exe'
        Resolve-E2ETool -Name 'npm.cmd' | Out-Null
        Resolve-E2ETool -Name 'npx.cmd' | Out-Null
        $nodeText = (& $nodeExe --version | Out-String).Trim()
        if ($nodeText -match '^v(\d+)\.' -and [int]$Matches[1] -lt 18) {
            throw "Node.js $nodeText is too old. Install Node.js 18 or later."
        }
        $token = [Environment]::GetEnvironmentVariable('CONTENSIVE_TEST_TOKEN', 'Process')
        Test-E2EEnvironment -Token $token
    }
    Write-Host "  Preflight ok for $($script:Cfg.Name)" -ForegroundColor Green
}

function Invoke-StepMerge {
    param([hashtable]$State)
    if ($State.kind -eq 'hotfix') {
        $State.steps['merge'].notes = 'hotfix: branch built directly'
        return 'skipped'
    }
    $repoPath = $script:Cfg.RepoPath
    Write-Host "  Merging dev into main for $($script:Cfg.Name)..."

    # Check if dev branch exists (local or remote)
    Invoke-RepoGit -Arguments @('rev-parse', '--verify', 'dev') | Out-Null
    $hasLocalDev = ($LASTEXITCODE -eq 0)
    Invoke-RepoGit -Arguments @('rev-parse', '--verify', 'origin/dev') | Out-Null
    $hasRemoteDev = ($LASTEXITCODE -eq 0)
    if (-not $hasLocalDev -and -not $hasRemoteDev) {
        Write-Host "  No dev branch found for $($script:Cfg.Name) - marking done" -ForegroundColor Yellow
        return
    }

    # Checkout main
    Invoke-RepoGit -Arguments @('checkout', 'main') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git checkout main failed in $repoPath" }

    Invoke-RepoGit -Arguments @('pull', 'origin', 'main') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git pull main failed in $repoPath" }

    # Fetch latest so origin/dev is current
    Invoke-RepoGit -Arguments @('fetch', 'origin') | Out-Null

    # Check if there are any differences between main and origin/dev
    $devRef = 'dev'
    if ($hasRemoteDev) { $devRef = 'origin/dev' }
    $diffOutput = Invoke-RepoGit -Arguments @('diff', "main..$devRef", '--stat')
    if (-not $diffOutput) {
        Write-Host "  No changes between main and dev for $($script:Cfg.Name) - marking done" -ForegroundColor Yellow
        return
    }

    Invoke-RepoGit -Arguments @('merge', $devRef) | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git merge dev failed in $repoPath - resolve conflicts manually" }
    Write-Host "  Merge complete for $($script:Cfg.Name)" -ForegroundColor Green
}

function Invoke-StepPackages {
    param([hashtable]$State, [bool]$UpdatePackages)
    if (-not $UpdatePackages) {
        $State.steps['packages'].notes = 'not requested (use -UpdatePackages)'
        Write-Host "  Package update not requested - skipping" -ForegroundColor Yellow
        return 'skipped'
    }
    $updateScript = Join-Path $script:ReleaseDir 'update-contensive-packages.ps1'
    if (-not (Test-Path $updateScript)) { throw "update-contensive-packages.ps1 not found at: $updateScript" }
    Write-Host "  Updating Contensive NuGet packages for $($script:Cfg.Name)..."
    & $updateScript -RepoPath $script:Cfg.RepoPath | Out-Host
    Write-Host "  NuGet update complete for $($script:Cfg.Name)" -ForegroundColor Green
}

function Invoke-StepBuild {
    param([hashtable]$State)
    $repoPath = $script:Cfg.RepoPath
    $buildPs1 = Join-Path $repoPath 'scripts\build.ps1'
    if (-not (Test-Path $buildPs1)) { throw "build.ps1 not found at $buildPs1" }

    Write-Host "  Building $($script:Cfg.Name) via scripts\build.ps1..."
    $buildStarted = (Get-Date).AddMinutes(-1)
    Reset-ArtifactFields -State $State
    $env:CONTENSIVE_NOPAUSE = '1'
    try {
        & powershell -NoProfile -ExecutionPolicy Bypass -File $buildPs1 | Out-Host
        $buildExit = $LASTEXITCODE
    } finally {
        Remove-Item Env:\CONTENSIVE_NOPAUSE -ErrorAction SilentlyContinue
    }
    if ($buildExit -ne 0) { throw "Build failed for $($script:Cfg.Name)" }

    # The newest collection zip under the deployment root (same finder publish uses)
    $zip = Find-CollectionZip -DeploymentPath $script:Cfg.DeploymentRoot
    if ($zip.LastWriteTime -lt $buildStarted) {
        throw "The build produced no new collection zip (newest is $($zip.FullName), written $($zip.LastWriteTime))."
    }
    $version = Get-E2EExpectedVersion -Zip $zip
    if (-not $version) { $version = $zip.Directory.Name }
    $State.version = $version
    $State.zip_path = $zip.FullName
    $State.zip_sha256 = (Get-FileHash -Path $zip.FullName -Algorithm SHA256).Hash
    $State.commit = (Invoke-RepoGit -Arguments @('rev-parse', 'HEAD') | Out-String).Trim()
    $State.steps['build'].notes = "version $version"
    Write-Host "  Build complete: $version" -ForegroundColor Green
    Write-Host "  Zip: $($zip.FullName)" -ForegroundColor DarkGray
    Write-Host "  SHA-256: $($State.zip_sha256)" -ForegroundColor DarkGray
}

function Invoke-StepTest {
    param([hashtable]$State)
    $testProjects = @(Get-TestProjects)
    if ($testProjects.Count -eq 0) {
        Write-Host "  No test project for $($script:Cfg.Name) - skipping" -ForegroundColor Yellow
        $State.steps['test'].notes = 'no test project'
        return 'skipped'
    }
    $passed = 0
    $failedCount = 0
    $skippedCount = 0
    foreach ($tp in $testProjects) {
        Write-Host "  Running tests: $($tp.Name)..."
        $lines = @(& dotnet test $tp.FullName --configuration Release | ForEach-Object { Write-Host $_; "$_" })
        $testExit = $LASTEXITCODE
        foreach ($line in $lines) {
            if ($line -match 'Failed:\s*(\d+),\s*Passed:\s*(\d+),\s*Skipped:\s*(\d+)') {
                $failedCount += [int]$Matches[1]
                $passed += [int]$Matches[2]
                $skippedCount += [int]$Matches[3]
            }
        }
        if ($testExit -ne 0) { throw "Tests failed for $($tp.Name) in $($script:Cfg.Name)" }
    }
    $State.steps['test'].passed = $passed
    $State.steps['test'].failed = $failedCount
    $State.steps['test'].skipped = $skippedCount
    $State.steps['test'].results = "passed=$passed failed=$failedCount skipped=$skippedCount"
    Write-Host "  Tests passed for $($script:Cfg.Name)" -ForegroundColor Green
}


# ===========================================================================
# E2E step (behaviour moved unchanged from release-runner.ps1 Invoke-StepE2E)
# ===========================================================================
function Invoke-StepE2E {
    param([hashtable]$State)

    $repoName = $script:Cfg.Name
    $repoPath = $script:Cfg.RepoPath
    $stepData = $State.steps['e2e']

    # --- Auto-skip: only a repo with no E2EPath has no suite ---
    if (-not $script:Cfg.E2EPath) {
        $stepData.notes = 'no e2e suite'
        Write-Host "  No e2e suite for $repoName - skipping" -ForegroundColor Yellow
        return 'skipped'
    }
    $e2ePath = $script:Cfg.E2EPath
    $e2eDir = Join-Path $repoPath $e2ePath
    if (-not (Test-Path (Join-Path $e2eDir 'playwright.config.ts'))) {
        $currentBranch = (Invoke-RepoGit -Arguments @('rev-parse', '--abbrev-ref', 'HEAD') | Out-String).Trim()
        throw "e2e suite configured as $e2ePath but $(Join-Path $e2ePath 'playwright.config.ts') not found in $repoPath (suite missing on branch '$currentBranch'). Check out the branch that has the suite, or mark e2e with -Reason."
    }

    # --- The zip to test is the one the build step recorded; it must still be that file ---
    if (-not $State.zip_path -or -not (Test-Path $State.zip_path)) {
        throw "No built collection zip is recorded. Run the build step first."
    }
    $zip = Get-Item -Path $State.zip_path
    $zipHash = (Get-FileHash -Path $zip.FullName -Algorithm SHA256).Hash
    if ($zipHash -ne $State.zip_sha256) {
        throw "Collection zip changed since the build step recorded it (recorded $($State.zip_sha256), now $zipHash). Re-run the build step."
    }

    # --- Settings: nothing has changed yet, so a failure here is clean ---
    # The deploy token is kept out of the process environment, so npm ci scripts, Playwright and
    # the test workers never inherit it. It is passed only to Invoke-ContensiveDeploy.
    $previousEnv = Get-E2EEnvironmentSnapshot
    $deployToken = [Environment]::GetEnvironmentVariable('CONTENSIVE_TEST_TOKEN', 'Process')
    [Environment]::SetEnvironmentVariable('CONTENSIVE_TEST_TOKEN', $null, 'Process')
    $setKeys = @()
    $lockDir = Join-Path $env:LOCALAPPDATA 'contensive'
    $lockFile = Join-Path $lockDir 'e2e-run.lock'
    $lockCreated = $false
    $lockAttempted = $false
    $lockHeldByOther = $false
    $pushed = $false
    $npxCmd = ''
    $warnings = @()

    try {
        $imported = Import-E2EEnvironment
        $setKeys = @($imported.setKeys)
        if ([string]::IsNullOrWhiteSpace($deployToken)) { $deployToken = $imported.token }
        Test-E2EEnvironment -Token $deployToken
        $baseUrl = $env:E2E_BASE_URL.TrimEnd('/')
        $siteName = ([Uri]$baseUrl).Host.Split('.')[0]

        # npm.cmd / npx.cmd / node.exe explicitly: the .ps1 shims fail under a restricted execution policy
        $nodeExe = Resolve-E2ETool -Name 'node.exe'
        $npmCmd = Resolve-E2ETool -Name 'npm.cmd'
        $npxCmd = Resolve-E2ETool -Name 'npx.cmd'
        $nodeText = (& $nodeExe --version | Out-String).Trim()
        if ($nodeText -match '^v(\d+)\.' -and [int]$Matches[1] -lt 18) {
            throw "Node.js $nodeText is too old. Install Node.js 18 or later."
        }

        # --- Machine lock: one e2e run at a time on this machine ---
        if (-not (Test-Path $lockDir)) { New-Item -ItemType Directory -Path $lockDir -Force | Out-Null }
        if (Test-Path $lockFile) {
            $lockInfo = Read-JsonFileOrNull -Path $lockFile
            $isLive = $false
            if ($lockInfo) {
                $lockProc = Get-Process -Id ([int]$lockInfo.pid) -ErrorAction SilentlyContinue
                $startedAt = $null
                try { $startedAt = [datetime]$lockInfo.started } catch { $startedAt = $null }
                if ($lockProc -and $startedAt -and ((Get-Date) - $startedAt).TotalHours -lt 3) { $isLive = $true }
            }
            if ($isLive) {
                throw "Another e2e run is in progress ($($lockInfo.repo), $($lockInfo.runId))"
            }
            Write-Host "  Removing stale e2e lock" -ForegroundColor Yellow
            Remove-Item $lockFile -Force
        }
        $runId = "$(Get-Date -Format 'yyyyMMdd-HHmmss')-$repoName"
        $lockJson = (@{ pid = $PID; runId = $runId; repo = $repoName; started = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ss') } | ConvertTo-Json -Compress)
        $lockStream = [System.IO.File]::Open($lockFile, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write)
        try {
            $lockWriter = New-Object System.IO.StreamWriter($lockStream)
            $lockWriter.Write($lockJson)
            $lockWriter.Flush()
        } finally {
            $lockStream.Close()
        }
        $lockCreated = $true

        $env:E2E_RUN_ID = $runId
        # the suite checks for this exact value (tests/e2e/helpers/env.ts), so it stays 'release-runner'
        $env:E2E_RUN_OWNER = 'release-runner'
        $env:CI = '1'

        Push-Location $e2eDir
        $pushed = $true
        $resultsDir = Join-Path $e2eDir 'e2e-results'
        $resultsFile = Join-Path $resultsDir 'results.json'
        if (-not (Test-Path $resultsDir)) { New-Item -ItemType Directory -Path $resultsDir -Force | Out-Null }
        # Remove results from earlier runs so stale files are never read as this run's
        foreach ($stale in @('results.json', 'run-info.json', 'site-lock.json')) {
            Remove-Item (Join-Path $resultsDir $stale) -Force -ErrorAction SilentlyContinue
        }

        # --- Install suite dependencies (no deploy token in the environment here) ---
        Write-Host "  Installing e2e dependencies (npm ci)..."
        & $npmCmd ci --no-audit --no-fund | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "npm ci failed in $e2eDir" }
        & $npxCmd playwright install chromium | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "playwright install chromium failed" }

        # --- Site lock on the test site ---
        Write-Host "  Acquiring the e2e lock on $baseUrl..."
        $lockAttempted = $true
        $lockExit = Invoke-E2ELockPhase -NpxPath $npxCmd -Action 'acquire'
        $lockResult = Read-JsonFileOrNull -Path (Join-Path $resultsDir 'site-lock.json')
        # The lock phase writes the same results.json the main run does: never let the main phase read it
        Remove-Item $resultsFile -Force -ErrorAction SilentlyContinue
        if ($lockExit -eq 0 -and $lockResult -and $lockResult.ok) {
            # held by us from here on (the finally releases it)
        } else {
            $heldBy = 'unknown'
            if ($lockResult -and $lockResult.heldBy) { $heldBy = "$($lockResult.heldBy)"; $lockHeldByOther = $true }
            throw "Test site is locked: $heldBy"
        }
        $manualJobNote = ''
        if ($lockResult.manualJob) {
            Write-Host "  WARNING: manual job build on test site: $($lockResult.manualJob)." -ForegroundColor Red
            Write-Host "  The e2e deploy replaces the collection on the test site." -ForegroundColor Red
            $manualJobNote = "manual job on site: $($lockResult.manualJob); "
        }

        # --- Deploy the exact zip the build step recorded (publish uploads the same file) ---
        $hash = $zipHash
        Write-Host "  Deploying $($zip.FullName) to $siteName..."
        # The token goes to the deploy call only, as a parameter
        $deployResult = @(Invoke-ContensiveDeploy -SiteUrl "$baseUrl/installCollection" -CollectionZip $zip.FullName `
            -SiteName $siteName -BearerToken $deployToken -NonInteractive -PassThruResult) |
            Where-Object { $_ -and $_.PSObject.Properties['Body'] } | Select-Object -Last 1
        # HTTP 200 alone is not enough: the endpoint reports the install result in the body
        if (-not $deployResult -or -not (Test-InstallResponseSuccess -Body $deployResult.Body)) {
            $bodyText = ''
            if ($deployResult) { $bodyText = "$($deployResult.Body)" }
            if ($bodyText.Length -gt 300) { $bodyText = $bodyText.Substring(0, 300) }
            throw "Install of $($zip.Name) on $siteName did not report success: $bodyText"
        }
        $stepData.artifact = $zip.FullName
        $stepData.artifact_sha256 = $hash

        # The installed version is not read back from the site (Jay, 2026-11-06: rely on the install
        # result). /installCollection is synchronous and reported success above. The site then
        # recycles, so wait E2E_SETTLE_SEC (default 30) before the readiness check, so the old app
        # domain is not mistaken for the new build.
        [Environment]::SetEnvironmentVariable('E2E_EXPECTED_VERSION', $null, 'Process')
        $versionNote = ''
        $settleSec = 30
        if ($env:E2E_SETTLE_SEC -and $env:E2E_SETTLE_SEC -match '^\d+$') { $settleSec = [int]$env:E2E_SETTLE_SEC }
        if ($settleSec -gt 0) {
            Write-Host "  Waiting $settleSec s for the site to recycle after the install..." -ForegroundColor DarkGray
            Start-Sleep -Seconds $settleSec
        }

        # --- Wait for the site to come back after the install ---
        # The install already reported success. Require two consecutive 200s so a still-serving
        # old app domain that is about to recycle does not count as ready.
        $timeoutSec = 180
        if ($env:E2E_READY_TIMEOUT_SEC -and $env:E2E_READY_TIMEOUT_SEC -match '^\d+$') { $timeoutSec = [int]$env:E2E_READY_TIMEOUT_SEC }
        $deadline = (Get-Date).AddSeconds($timeoutSec)
        $okInARow = 0
        $siteReady = $false
        while ((Get-Date) -lt $deadline) {
            $gotOk = $false
            try {
                $resp = Invoke-WebRequest -Uri "$baseUrl/" -UseBasicParsing -TimeoutSec 30
                if ($resp.StatusCode -eq 200) { $gotOk = $true }
            } catch {
                # not up yet
            }
            if ($gotOk) { $okInARow++ } else { $okInARow = 0 }
            if ($okInARow -ge 2) { $siteReady = $true; break }
            Start-Sleep -Seconds 5
        }
        if (-not $siteReady) { throw "Test site did not respond after deploy" }

        # --- Main run (no --grep on the CLI: it would filter out the setup projects) ---
        Write-Host "  Running Playwright suite..."
        Remove-Item $resultsFile -Force -ErrorAction SilentlyContinue
        & $npxCmd playwright test | Out-Host
        $pwExit = $LASTEXITCODE

        # --- Results ---
        $results = Read-JsonFileOrNull -Path $resultsFile
        $runInfo = Read-JsonFileOrNull -Path (Join-Path $resultsDir 'run-info.json')

        # --- Secret scan of the suite output, before anything is archived ---
        # scripts\scan-secrets.mjs is optional in the suite. Exit 1 = a secret value was found, 2 = warning.
        $scanScript = Join-Path $e2eDir 'scripts\scan-secrets.mjs'
        if (Test-Path $scanScript) {
            Write-Host "  Scanning e2e output for secret values..."
            & $nodeExe 'scripts/scan-secrets.mjs' | Out-Host
            $scanExit = $LASTEXITCODE
            if ($scanExit -eq 1) {
                throw "secret value found in e2e output (nothing was archived). Review $(Join-Path $e2eDir 'e2e-results') and the suite's scan-secrets output, remove the leak, then re-run e2e."
            }
            if ($scanExit -eq 2) {
                Write-Host "  WARNING: scan-secrets.mjs reported warnings (exit 2) - see its output above." -ForegroundColor Yellow
                $warnings += 'scan-secrets warnings'
            } elseif ($scanExit -ne 0) {
                throw "scan-secrets.mjs failed with exit code $scanExit"
            }
        }

        # --- Archive the report ---
        $reportRoot = 'C:\Deployments\e2e-reports'
        if ($env:E2E_REPORT_ROOT) { $reportRoot = $env:E2E_REPORT_ROOT }
        $dest = Join-Path (Join-Path $reportRoot $repoName) $runId
        New-Item -ItemType Directory -Path $dest -Force | Out-Null
        foreach ($folder in @('playwright-report', 'e2e-results')) {
            $src = Join-Path $e2eDir $folder
            if (Test-Path $src) { Copy-Item -Path $src -Destination (Join-Path $dest $folder) -Recurse -Force }
        }
        $stepData.report = Join-Path $dest 'playwright-report\index.html'

        if (-not $results -or -not $results.stats) {
            throw "Playwright produced no readable results.json (exit $pwExit) - see $dest"
        }
        $passed = [int]$results.stats.expected
        $failedCount = [int]$results.stats.unexpected
        $flaky = [int]$results.stats.flaky
        $skippedTests = [int]$results.stats.skipped
        $stepData.results = "passed=$passed failed=$failedCount flaky=$flaky skipped=$skippedTests"
        $stepData.passed = $passed
        $stepData.failed = $failedCount
        $stepData.flaky = $flaky
        $stepData.skipped = $skippedTests

        # --- Decide ---
        if ($runInfo -and $null -ne $runInfo.propertiesRestored -and $runInfo.propertiesRestored -eq $false) {
            throw "Site properties were NOT restored on the test site. Restore from $dest\e2e-results\run-info.json (snapshot section) before anyone tests."
        }
        if ($pwExit -ne 0 -or $failedCount -gt 0) {
            throw "$failedCount e2e test(s) failed - report: $($stepData.report)"
        }
        # A green run that ran nothing is not a pass
        if ($passed -lt 1) {
            throw "e2e run passed 0 tests (skipped=$skippedTests) - the suite did not run. Report: $($stepData.report)"
        }
        $ranProjects = @(Get-PlaywrightProjectNames -Node $results)
        $missingProjects = @(@('smoke', 'seed', 'regression') | Where-Object { $ranProjects -notcontains $_ })
        if ($missingProjects.Count -gt 0) {
            throw "e2e results do not contain project(s): $($missingProjects -join ', ') (found: $($ranProjects -join ', ')) - the suite did not run fully. Report: $($stepData.report)"
        }
        $warnNote = ''
        if ($warnings.Count -gt 0) { $warnNote = "; $($warnings -join ', ')" }
        $stepData.notes = "$manualJobNote$versionNote$passed passed, $flaky flaky, $skippedTests skipped$warnNote"
        Write-Host "  E2E passed for $repoName" -ForegroundColor Green
        if ($flaky -gt 0) { Write-Host "  $flaky flaky test(s) - see report" -ForegroundColor Yellow }
    } finally {
        # Must not throw: every cleanup action is guarded.
        # Release (and settings restore) whenever the acquire phase ran, unless we know another run holds the lock.
        if ($lockAttempted -and -not $lockHeldByOther -and $npxCmd) {
            try {
                $releaseExit = Invoke-E2ELockPhase -NpxPath $npxCmd -Action 'release'
                if ($releaseExit -ne 0) {
                    Write-Host "  WARNING: releasing the e2e lock on the test site failed. Clear 'E2E Lock' in Site Properties." -ForegroundColor Red
                }
            } catch {
                Write-Host "  WARNING: releasing the e2e lock on the test site failed. Clear 'E2E Lock' in Site Properties." -ForegroundColor Red
            }
        }
        if ($pushed) { try { Pop-Location } catch { } }
        $deployToken = $null
        Remove-E2EEnvironment -Keys $setKeys -Previous $previousEnv
        if ($lockCreated) { Remove-Item $lockFile -Force -ErrorAction SilentlyContinue }
    }
}

function Invoke-StepPublish {
    param([hashtable]$State)

    # Publish gate: e2e passed (or was overridden/skipped) and the zip is the one e2e tested
    Test-PublishGate -State $State

    $name = $script:Cfg.CollectionName
    $version = $State.version
    if (-not $State.zip_path -or -not (Test-Path $State.zip_path)) { throw "No built collection zip is recorded. Run the build step." }
    $zipNow = (Get-FileHash -Path $State.zip_path -Algorithm SHA256).Hash
    if ($zipNow -ne $State.zip_sha256) {
        throw "Collection zip changed since the build step recorded it. Re-run the build step."
    }

    # No suite: the person confirms the build on a local site instead
    $e2e = $State.steps['e2e']
    if ($e2e.status -eq 'skipped' -and -not $e2e.override_reason) {
        if (-not (Read-YesNo -Question 'Verified on the local site?')) {
            Write-Host "  Not published. Verify the build on a local site, then run the publish step again." -ForegroundColor Yellow
            return 'pending'
        }
        $State.steps['publish'].notes = "verified on the local site by $($env:USERNAME)"
    }

    # build.ps1 copies each package to the local feed; publish checks they are there
    foreach ($id in @($script:Cfg.NuGetPackageIds)) {
        if (-not $id) { continue }
        $pkg = Join-Path 'C:\NuGetLocalPackages' "$id.$version.nupkg"
        if (-not (Test-Path $pkg)) { throw "NuGet package not found: $pkg (the build should have created it)" }
    }

    if (-not (Read-YesNo -Question "Publish $name $version to the addon library?")) {
        Write-Host "  Not published. Run the publish step again when ready." -ForegroundColor Yellow
        return 'pending'
    }

    Write-Host "  Publishing '$name' via shared deploy module..."
    $deployArgs = @{
        CollectionName = $name
        CollectionPath = $script:Cfg.CollectionPath
        DeploymentPath = $script:Cfg.DeploymentRoot
    }
    if ($script:Cfg.UiPath) { $deployArgs['UiPath'] = $script:Cfg.UiPath }
    Invoke-AddonLibraryDeploy @deployArgs | Out-Host
    $State.steps['publish'].published = (Get-Date -Format 'yyyy-MM-ddTHH:mm:ss')
    Write-Host "  Publish complete for $name $version" -ForegroundColor Green
}

function Invoke-StepRecord {
    param([hashtable]$State)
    $repoPath = $script:Cfg.RepoPath
    $version = $State.version
    if (-not $version) { throw "No version recorded. Run the build step." }
    if ($State.steps['publish'].status -ne 'done') { throw "Publish is not done." }

    # The record is committed on the branch that was built: main, or the hotfix branch
    $targetBranch = 'main'
    if ($State.kind -eq 'hotfix') { $targetBranch = $State.branch }
    $current = (Invoke-RepoGit -Arguments @('rev-parse', '--abbrev-ref', 'HEAD') | Out-String).Trim()
    if ($current -ne $targetBranch) {
        Invoke-RepoGit -Arguments @('checkout', $targetBranch, '--') | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "git checkout $targetBranch failed in $repoPath" }
    }
    $head = (Invoke-RepoGit -Arguments @('rev-parse', 'HEAD') | Out-String).Trim()
    if ($State.commit -and $head -ne $State.commit) {
        throw "$targetBranch is at $head but the build was made from $($State.commit). Do not record a release for a different commit."
    }
    $dirty = Invoke-RepoGit -Arguments @('status', '--porcelain', '--', '.', ':(exclude).release')
    if ($dirty) { throw "Working tree not clean in $repoPath" }

    $tag = "v$version"
    $existingTag = Invoke-RepoGit -Arguments @('tag', '--list', $tag)
    if ($existingTag) { throw "Tag $tag already exists in $repoPath" }

    $testStep = $State.steps['test']
    $e2eStep = $State.steps['e2e']
    $record = [ordered]@{
        version         = $version
        repo            = $script:Cfg.Name
        collection      = $script:Cfg.CollectionName
        kind            = $State.kind
        branch          = $targetBranch
        commit          = $head
        zip_sha256      = $State.zip_sha256
        test_results    = "$($testStep.results)"
        test_status     = "$($testStep.status)"
        e2e_status      = "$($e2eStep.status)"
        e2e_results     = "$($e2eStep.results)"
        e2e_report      = "$($e2eStep.report)"
        override_reason = "$($e2eStep.override_reason)"
        published       = "$($State.steps['publish'].published)"
        user            = "$($env:USERNAME)"
    }
    $releasesDir = Join-Path $repoPath 'releases'
    if (-not (Test-Path $releasesDir)) { New-Item -ItemType Directory -Path $releasesDir -Force | Out-Null }
    $recordFile = Join-Path $releasesDir "$version.json"
    ($record | ConvertTo-Json -Depth 4) | Set-Content -Path $recordFile -Encoding UTF8

    Invoke-RepoGit -Arguments @('add', '--', "releases/$version.json") | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git add failed for the release record" }
    Invoke-RepoGit -Arguments @('commit', '-m', "Release $version") | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git commit failed for the release record" }
    Invoke-RepoGit -Arguments @('tag', '-a', $tag, '-m', "Release $version") | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git tag $tag failed" }
    Write-Host "  Committed releases/$version.json and tagged $tag" -ForegroundColor Green

    if (Read-YesNo -Question "Push $targetBranch and tag $tag to origin?") {
        Invoke-RepoGit -Arguments @('push', 'origin', $targetBranch) | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "git push origin $targetBranch failed. Push by hand: git push origin $targetBranch; git push origin $tag" }
        Invoke-RepoGit -Arguments @('push', 'origin', $tag) | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "git push origin $tag failed. Push by hand: git push origin $tag" }
        Write-Host "  Pushed $targetBranch and $tag" -ForegroundColor Green
    } else {
        $State.steps['record'].notes = "not pushed. Run: git push origin $targetBranch; git push origin $tag"
        Write-Host "  Not pushed. When ready: git -C `"$repoPath`" push origin $targetBranch; git -C `"$repoPath`" push origin $tag" -ForegroundColor Yellow
    }
    if ($State.kind -eq 'hotfix') {
        Write-Host "  Hotfix released. Now open PRs to merge $targetBranch into main and dev." -ForegroundColor Green
    }
}

# ===========================================================================
# Step runner
# ===========================================================================
function Invoke-ReleaseStep {
    param([hashtable]$State, [string]$StepName, [bool]$UpdatePackages)

    $timestamp = Get-Date -Format 'yyyy-MM-ddTHH:mm:ss'
    $stepRec = $State.steps[$StepName]
    $result = $null
    try {
        $result = switch ($StepName) {
            'preflight' { Invoke-StepPreflight -State $State }
            'merge'     { Invoke-StepMerge     -State $State }
            'packages'  { Invoke-StepPackages  -State $State -UpdatePackages $UpdatePackages }
            'build'     { Invoke-StepBuild     -State $State }
            'test'      { Invoke-StepTest      -State $State }
            'e2e'       { Invoke-StepE2E       -State $State }
            'publish'   { Invoke-StepPublish   -State $State }
            'record'    { Invoke-StepRecord    -State $State }
        }
        # handlers return 'skipped', 'pending' or nothing; ignore any stray pipeline output before that
        $last = $null
        $items = @($result)
        if ($items.Count -gt 0) { $last = $items[$items.Count - 1] }
        $stepRec.timestamp = $timestamp
        if ($last -eq 'skipped') {
            $stepRec.status = 'skipped'
        } elseif ($last -eq 'pending') {
            $stepRec.status = 'pending'
        } else {
            $stepRec.status = 'done'
        }
        return $true
    } catch {
        Write-Host "  ERROR: $($_.Exception.Message)" -ForegroundColor Red
        $stepRec.status = 'failed'
        $stepRec.timestamp = $timestamp
        $stepRec.notes = $_.Exception.Message
        return $false
    }
}

function Set-ManualMark {
    param([hashtable]$State, [string]$Mark, [string]$StepName, [string]$Reason)

    $stepRec = $State.steps[$StepName]
    if ($StepName -eq 'e2e') {
        if (($Mark -eq 'done' -or $Mark -eq 'skipped') -and [string]::IsNullOrWhiteSpace($Reason)) {
            throw "-Mark $Mark -Step e2e is an override and needs -Reason '<why>'."
        }
        if ($Mark -eq 'pending' -or $Mark -eq 'failed') {
            # a re-run or a failure clears any override and the tested artifact
            foreach ($k in @('override_reason', 'override_user', 'override_time', 'artifact', 'artifact_sha256', 'report', 'results')) {
                if ($stepRec.ContainsKey($k)) { $stepRec.Remove($k) }
            }
        }
        if (($Mark -eq 'done' -or $Mark -eq 'skipped')) {
            $stepRec.override_reason = $Reason
            $stepRec.override_user = "$($env:USERNAME)"
            $stepRec.override_time = (Get-Date -Format 'yyyy-MM-ddTHH:mm:ss')
        }
    }
    if ($StepName -eq 'build' -and ($Mark -eq 'pending' -or $Mark -eq 'failed')) {
        Reset-ArtifactFields -State $State
    }
    $stepRec.status = $Mark
    $stepRec.timestamp = (Get-Date -Format 'yyyy-MM-ddTHH:mm:ss')
    if ($Mark -eq 'pending') { $stepRec.notes = '' }
    elseif ($Reason) { $stepRec.notes = "marked $Mark by hand: $Reason" }
    else { $stepRec.notes = "marked $Mark by hand" }
    Write-Host "  Marked $StepName as $Mark" -ForegroundColor Yellow
}

# ===========================================================================
# Hotfix setup (same validations as release-runner.ps1)
# ===========================================================================
function Initialize-HotfixBranch {
    <#
    .SYNOPSIS
        Validates the branch name, requires a clean tree, checks the branch out and fast-forwards it.
        Returns the branch to go back to, and sets $script:HotfixHead.
    #>
    param([string]$Branch)
    $repoPath = $script:Cfg.RepoPath
    if (-not (Test-Path $repoPath)) { throw "Repo path not found: $repoPath" }

    # Validate the branch name before it reaches any git command
    if ($Branch -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]*$' -or $Branch -match '\.\.' -or $Branch.EndsWith('/') -or $Branch.EndsWith('.lock')) {
        throw "Branch name '$Branch' is not a safe git branch name."
    }
    if (@('main', 'master', 'dev') -contains $Branch) {
        throw "A hotfix runs on its own branch, not '$Branch'."
    }
    Invoke-GitCommand -Arguments @('check-ref-format', '--branch', $Branch) | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Branch name '$Branch' is not a valid git branch name." }

    $dirty = Invoke-RepoGit -Arguments @('status', '--porcelain', '--', '.', ':(exclude).release')
    if ($dirty) { throw "Working tree not clean in $repoPath" }
    $originalBranch = (Invoke-RepoGit -Arguments @('rev-parse', '--abbrev-ref', 'HEAD') | Out-String).Trim()
    if ($originalBranch -eq 'HEAD') {
        # detached: return to the commit
        $originalBranch = (Invoke-RepoGit -Arguments @('rev-parse', 'HEAD') | Out-String).Trim()
    }
    Invoke-RepoGit -Arguments @('fetch', 'origin') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git fetch origin failed in $repoPath" }
    Invoke-RepoGit -Arguments @('rev-parse', '--verify', '--quiet', "refs/remotes/origin/$Branch") | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Branch '$Branch' does not exist on origin. Push it first." }

    # From here the caller must return to $originalBranch, so hand it back through a script variable first
    $script:HotfixReturnTo = $originalBranch
    Invoke-RepoGit -Arguments @('checkout', $Branch, '--') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git checkout $Branch failed in $repoPath (check that the tree is clean and the branch exists)" }
    Invoke-RepoGit -Arguments @('pull', '--ff-only', 'origin', $Branch) | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git pull --ff-only origin $Branch failed in $repoPath" }
    Invoke-RepoGit -Arguments @('merge-base', '--is-ancestor', 'origin/main', 'HEAD') | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Host "  WARNING: $Branch does not contain origin/main" -ForegroundColor Yellow
    }
    $script:HotfixHead = (Invoke-RepoGit -Arguments @('rev-parse', 'HEAD') | Out-String).Trim()
}

function Reset-StateForMovedBranch {
    param([hashtable]$State, [string]$HeadFull)
    $oldCommit = "$($State.commit)".Trim()
    if ($oldCommit -and $oldCommit -ne $HeadFull) {
        Write-Host "  Branch moved from $oldCommit to $HeadFull since the last run: resetting build, test, e2e, publish and record to pending" -ForegroundColor Yellow
        foreach ($resetStep in @('build', 'test', 'e2e', 'publish', 'record')) {
            $old = $State.steps[$resetStep]
            # a structural skip (no test project, no suite) stays; anything else, including an override, is redone
            if ($old.status -eq 'skipped' -and -not $old.override_reason) { continue }
            $State.steps[$resetStep] = New-StepRecord
        }
        Reset-ArtifactFields -State $State
    }
    $State.commit = $HeadFull
}

# ===========================================================================
# Entry point
# ===========================================================================
function Invoke-AddonRelease {
    <#
    .SYNOPSIS
        Runs one addon repo's release. Called by the repo's scripts\release.ps1.
        Sets $global:LASTEXITCODE: 0 when it finished (or stopped waiting for an answer), 1 on a failure.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$RepoPath,
        [Parameter(Mandatory)][string]$CollectionName,
        [Parameter(Mandatory)][string]$CollectionPath,
        [Parameter(Mandatory)][string]$DeploymentRoot,
        [string]$UiPath = '',
        [string]$SolutionPath = '',
        [string]$E2EPath = '',
        [string[]]$NuGetPackageIds = @(),

        [switch]$Status,
        [ValidateSet('', 'preflight', 'merge', 'packages', 'build', 'test', 'e2e', 'publish', 'record')]
        [string]$Step = '',
        [switch]$Retry,
        [ValidateSet('', 'done', 'failed', 'skipped', 'pending', 'blocked')]
        [string]$Mark = '',
        [string]$Reason = '',
        [switch]$New,
        [switch]$Force,
        [switch]$UpdatePackages,
        [switch]$Hotfix,
        [string]$Branch = '',
        [switch]$SetupE2E,
        [switch]$CheckE2E
    )

    $ErrorActionPreference = 'Stop'
    $global:LASTEXITCODE = 0
    $script:HotfixReturnTo = ''
    $script:HotfixHead = ''
    $resolvedRepo = $RepoPath
    if (Test-Path $RepoPath) { $resolvedRepo = (Resolve-Path $RepoPath).Path }
    $script:Cfg = @{
        RepoPath        = $resolvedRepo
        Name            = (Split-Path -Leaf $resolvedRepo)
        CollectionName  = $CollectionName
        CollectionPath  = $CollectionPath
        DeploymentRoot  = $DeploymentRoot
        UiPath          = $UiPath
        SolutionPath    = $SolutionPath
        E2EPath         = $E2EPath
        NuGetPackageIds = @($NuGetPackageIds | Where-Object { $_ })
    }

    try {
        # --- Commands that never touch the release state ---
        if ($SetupE2E) { Invoke-E2ESetupCommand; return }
        if ($CheckE2E) {
            $checkExit = Invoke-E2ECheckCommand
            $global:LASTEXITCODE = [int]$checkExit
            return
        }
        if (-not (Test-Path $script:Cfg.RepoPath)) { throw "Repo path not found: $($script:Cfg.RepoPath)" }
        if ($Hotfix -and -not $Branch) { throw "-Hotfix needs -Branch <hotfix branch>." }
        if ($Branch -and -not $Hotfix) { throw "-Branch is only used with -Hotfix." }
        if ($Mark -and -not $Step) { throw "-Mark needs -Step <name>." }
        if ($Mark -and $Hotfix) { throw "-Mark works on the current release state; leave out -Hotfix." }

        $state = Read-ReleaseState

        if ($Status) { Show-ReleaseStatus -State $state; return }

        # --- -Mark ---
        if ($Mark) {
            if (-not $state) { throw "No release in progress. Start one first." }
            Set-ManualMark -State $state -Mark $Mark -StepName $Step -Reason $Reason
            Save-ReleaseState -State $state
            Show-ReleaseStatus -State $state
            return
        }

        # --- -New ---
        if ($New) {
            if ((Test-ReleaseInProgress -State $state) -and -not $Force) {
                throw "A release is in progress (version '$($state.version)'). Finish it, or use -New -Force to throw its state away."
            }
            $state = $null
            $stateFile = Get-StatePath
            if (Test-Path $stateFile) { Remove-Item $stateFile -Force }
            Write-Host "  Release state reset." -ForegroundColor Yellow
        }

        # --- Which release is this? ---
        $kind = 'release'
        if ($Hotfix) { $kind = 'hotfix' }
        if ($state) {
            if ($state.steps['record'].status -eq 'done') {
                Write-Host "The last release ($($state.version)) is complete. Run with -New to start the next one." -ForegroundColor Cyan
                return
            }
            if ($state.kind -ne $kind) {
                throw "The release in progress is a '$($state.kind)'; this run asked for a '$kind'. Finish it, or use -New -Force."
            }
            if ($kind -eq 'hotfix' -and $state.branch -ne $Branch) {
                throw "The hotfix in progress is on branch '$($state.branch)', not '$Branch'. Finish it, or use -New -Force."
            }
        }

        $runnable = $script:StepOrder
        if ($Step) { $runnable = @($Step) }

        try {
            if ($Hotfix) {
                Write-Host ""
                Write-Host "Hotfix $Branch for $($script:Cfg.Name)" -ForegroundColor Cyan
                Initialize-HotfixBranch -Branch $Branch
            }
            if (-not $state) { $state = New-ReleaseState -Kind $kind -Branch $Branch }
            if ($Hotfix) { Reset-StateForMovedBranch -State $state -HeadFull $script:HotfixHead }
            Save-ReleaseState -State $state

            $stopped = $false
            # preflight runs first on every run that executes a step (except when it is the step asked for)
            $queue = @('preflight')
            foreach ($n in $script:StepOrder) { if ($n -ne 'preflight') { $queue += $n } }
            foreach ($name in $queue) {
                $isTarget = ($runnable -contains $name)
                if ($name -eq 'preflight') { $isTarget = $true }
                $rec = $state.steps[$name]

                if (-not $isTarget) {
                    # a step before the one asked for must already be finished
                    if ($Step -and $script:StepOrder.IndexOf($name) -lt $script:StepOrder.IndexOf($Step)) {
                        if ($rec.status -ne 'done' -and $rec.status -ne 'skipped') {
                            throw "Cannot run '$Step': step '$name' is $($rec.status). Run it first."
                        }
                    }
                    continue
                }

                Write-Host ""
                Write-Host "--- $($script:Cfg.Name) / $name ---" -ForegroundColor White

                if ($name -ne 'preflight') {
                    $current = $rec.status
                    # -UpdatePackages after an earlier no-op run of the packages step (never in a hotfix)
                    if ($name -eq 'packages' -and $UpdatePackages -and $current -eq 'skipped' -and $state.kind -ne 'hotfix') {
                        $current = 'pending'
                    }
                    if ($current -eq 'failed') {
                        if ($Retry) {
                            $state.steps[$name] = New-StepRecord
                            $rec = $state.steps[$name]
                            Write-Host "  Reset $name from failed to pending" -ForegroundColor Yellow
                            $current = 'pending'
                        } else {
                            Write-Host "  '$name' failed earlier: $($rec.notes)" -ForegroundColor Red
                            Write-Host "  Fix it, then re-run with -Retry." -ForegroundColor Red
                            $global:LASTEXITCODE = 1
                            $stopped = $true
                            break
                        }
                    }
                    if ($current -eq 'done' -or $current -eq 'skipped') {
                        Write-Host "  Already $current" -ForegroundColor DarkGray
                        continue
                    }
                    if ($current -eq 'blocked') {
                        Write-Host "  '$name' is blocked. Resolve it, then mark it pending." -ForegroundColor Magenta
                        $stopped = $true
                        break
                    }
                } else {
                    # preflight is cheap and the tree can change between runs: always redo it
                    $state.steps['preflight'] = New-StepRecord
                }

                Invoke-ReleaseStep -State $state -StepName $name -UpdatePackages ([bool]$UpdatePackages) | Out-Null
                Save-ReleaseState -State $state
                $newStatus = $state.steps[$name].status
                if ($newStatus -eq 'pending') {
                    Write-Host "  '$name' is waiting. Run it again when ready." -ForegroundColor Yellow
                    $stopped = $true
                    break
                }
                if ($newStatus -ne 'done' -and $newStatus -ne 'skipped') {
                    Write-Host "  Release stopped at '$name' ($newStatus). Fix it, then re-run with -Retry." -ForegroundColor Red
                    $global:LASTEXITCODE = 1
                    $stopped = $true
                    break
                }
            }

            if (-not $stopped -and $state.steps['record'].status -eq 'done') {
                Write-Host ""
                Write-Host "Release $($state.version) complete." -ForegroundColor Green
            }
            Show-ReleaseStatus -State $state
        } finally {
            # Leave the repo on the branch it was on, so a later release step does not build the hotfix branch
            if ($script:HotfixReturnTo) {
                try {
                    Invoke-RepoGit -Arguments @('checkout', $script:HotfixReturnTo, '--') | Out-Null
                    if ($LASTEXITCODE -ne 0) {
                        Write-Host "  WARNING: could not switch $($script:Cfg.RepoPath) back to '$($script:HotfixReturnTo)'. Run: git -C $($script:Cfg.RepoPath) checkout $($script:HotfixReturnTo)" -ForegroundColor Red
                    } else {
                        Write-Host "  Returned $($script:Cfg.Name) to '$($script:HotfixReturnTo)'" -ForegroundColor DarkGray
                    }
                } catch {
                    Write-Host "  WARNING: could not switch $($script:Cfg.RepoPath) back to '$($script:HotfixReturnTo)'. Run: git -C $($script:Cfg.RepoPath) checkout $($script:HotfixReturnTo)" -ForegroundColor Red
                }
            }
        }
    } catch {
        Write-Host ""
        Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
        $global:LASTEXITCODE = 1
    }
}

Export-ModuleMember -Function Invoke-AddonRelease
