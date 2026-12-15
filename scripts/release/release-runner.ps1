<#
.SYNOPSIS
    Contensive5 core release runner. Builds, tests and publishes the core only.

.DESCRIPTION
    Runs five steps in order: merge, build, test, publish, record.
    Nothing here builds, tests or publishes any addon repo (see docs/addon-release.md).

    State for the release in progress is kept in .release\current.json in the repo root
    (git-ignored). The permanent record of a finished release is releases\<version>.json,
    committed on main and tagged v<version> by the record step.

    Steps:
      merge    checkout main, merge origin/dev. Nothing is pushed.
      build    scripts\build-core.cmd /nopause, then finds the new version folder under
               C:\Deployments\Contensive5-Core and records version, zip path and zip SHA-256.
      test     extracts contensive.zip, runs upgrade-full.ps1 (Administrator), then dotnet test
               on the *Test*.csproj projects (ProcessorTests, ModelsTests).
      publish  uploads the version folder to s3://contensive/current (automates
               etc\s3-deploy-NOT-ELEVATED.cmd). Shows the dry run and asks for a typed y.
      record   writes releases\<version>.json, commits it on main, tags v<version>,
               then asks before pushing main and the tag.

.PARAMETER Status
    Show the release in progress and the last 5 files in releases\. This is the default.

.PARAMETER Report
    Like -Status, and also prints the content of the last 5 release records.

.PARAMETER New
    Start a new release (resets .release\current.json, archives nothing). Refuses if a
    release is in progress unless -Force is given.

.PARAMETER Force
    With -New: reset even though a release is in progress.

.PARAMETER Step
    Run one step: merge, build, test, publish or record. With -Mark: the step to mark.
    Use -Run to run all remaining steps instead.

.PARAMETER Run
    With no -Step: run all remaining steps in order, stopping at the first step that fails
    or does not finish. With none of -Step, -Run, -Retry the runner only shows the status.

.PARAMETER Retry
    Reset a failed step to pending and run it again. With no -Step, retries the failed step
    and carries on with the rest (implies -Run).

.PARAMETER Mark
    Set a step status by hand: done, failed, skipped, pending, blocked. Needs -Step.
    Marking a step pending or failed also resets every later step to pending, because
    their results no longer apply. Marking done or skipped is a deliberate override and
    leaves the later steps alone.

.PARAMETER Reason
    With -Mark: why the step is being marked by hand. Stored in the step notes.

.PARAMETER Help
    Show this help (also: --help, -h, /?, or Get-Help .\release-runner.ps1 -Detailed).

.PARAMETER Rest
    Not for use. Collects --help, -h, /?, help and unknown arguments so the runner can show the help or refuse them.

.EXAMPLE
    .\release-runner.ps1 -New
    .\release-runner.ps1 -Status
    .\release-runner.ps1 -Step merge
    .\release-runner.ps1 -Run
    .\release-runner.ps1 -Step build -Retry
    .\release-runner.ps1 -Mark done -Step merge -Reason "merged by hand, conflicts resolved"
    .\release-runner.ps1 -Report
    .\release-runner.ps1 -New -Force
    .\release-runner.ps1 -Help
#>
#Requires -Version 5.1
# (#Requires sits below the help block: above it, Get-Help no longer finds the help)
[CmdletBinding(PositionalBinding = $false)]
param(
    [switch]$Status,

    [switch]$Report,

    [switch]$New,

    [switch]$Force,

    [ValidateSet('merge', 'build', 'test', 'publish', 'record')]
    [string]$Step,

    [switch]$Run,

    [switch]$Retry,

    [ValidateSet('done', 'failed', 'skipped', 'pending', 'blocked')]
    [string]$Mark,

    [string]$Reason = '',

    [switch]$Help,

    # Catches --help, /? and any argument the runner does not know
    [Parameter(ValueFromRemainingArguments = $true, DontShow)]
    [string[]]$Rest
)

if ($Help -or ($Rest | Where-Object { $_ -in @('--help', '-h', '/?', '-?', 'help', '/help') })) {
    Get-Help $PSCommandPath -Detailed
    exit 0
}
if ($Rest) {
    Write-Host "Unknown argument(s): $($Rest -join ' '). Run .\release-runner.ps1 -Help for the list." -ForegroundColor Red
    exit 1
}

$ErrorActionPreference = 'Stop'

# One canonical step order.
$script:stepOrder = @('merge', 'build', 'test', 'publish', 'record')

$script:scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
$script:repoRoot = (Resolve-Path (Join-Path $script:scriptDir '..\..')).Path
$script:stateDir = Join-Path $script:repoRoot '.release'
$script:statePath = Join-Path $script:stateDir 'current.json'
$script:recordsDir = Join-Path $script:repoRoot 'releases'
$script:deployRoot = 'C:\Deployments\Contensive5-Core'
$script:s3Target = 's3://contensive/current'
$script:state = $null
$script:stepNote = ''

# ===========================================================================
# Helpers
# ===========================================================================
function Get-Timestamp {
    return (Get-Date -Format 'yyyy-MM-ddTHH:mm:ss')
}

function Write-TextFile {
    # UTF-8 without BOM on Windows PowerShell 5.1
    param([string]$Path, [string]$Text)
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    [System.IO.File]::WriteAllText($Path, $Text, (New-Object System.Text.UTF8Encoding($false)))
}

function Invoke-Native {
    <#
    .SYNOPSIS
        Runs a native command, merges stderr into the output (so 5.1 does not raise on it),
        optionally echoes the output, and returns the exit code and output lines.
    #>
    param([string]$FilePath, [string[]]$Arguments, [switch]$Quiet)
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $lines = New-Object System.Collections.Generic.List[string]
    $code = 0
    try {
        & $FilePath @Arguments 2>&1 | ForEach-Object {
            $text = "$_"
            $lines.Add($text)
            if (-not $Quiet) { Write-Host "    $text" }
        }
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $prev
    }
    return [pscustomobject]@{ ExitCode = $code; Output = $lines.ToArray() }
}

function Invoke-Git {
    param([string[]]$Arguments)
    $full = @('-C', $script:repoRoot) + $Arguments
    return (Invoke-Native -FilePath 'git' -Arguments $full -Quiet)
}

function Assert-GitOk {
    param($Result, [string]$What)
    if ($Result.ExitCode -ne 0) {
        $detail = ($Result.Output -join ' ').Trim()
        throw "$What failed (exit $($Result.ExitCode)): $detail"
    }
}

function Read-Confirm {
    param([string]$Prompt)
    $answer = Read-Host $Prompt
    return ($answer.Trim() -eq 'y')
}

function Get-ZipSha256 {
    param([string]$Path)
    return (Get-FileHash -Path $Path -Algorithm SHA256).Hash.ToLower()
}

# ===========================================================================
# State
# ===========================================================================
function New-StepData {
    return [pscustomobject]@{ status = 'pending'; timestamp = ''; notes = '' }
}

function New-ReleaseState {
    $steps = [ordered]@{}
    foreach ($name in $script:stepOrder) { $steps[$name] = New-StepData }
    return [pscustomobject]@{
        started    = (Get-Timestamp)
        startedBy  = "$env:USERNAME"
        version    = $null
        commit     = $null
        folder     = $null
        zipPath    = $null
        zipSha256  = $null
        builtAt    = $null
        test       = $null
        publish    = $null
        steps      = [pscustomobject]$steps
    }
}

function Save-State {
    $json = $script:state | ConvertTo-Json -Depth 8
    Write-TextFile -Path $script:statePath -Text $json
}

function Read-State {
    if (-not (Test-Path $script:statePath)) { return $null }
    try {
        $loaded = Get-Content -Path $script:statePath -Raw | ConvertFrom-Json
        if ($null -eq $loaded -or $null -eq $loaded.steps) { throw 'no steps in file' }
    } catch {
        throw "Cannot read $($script:statePath) ($($_.Exception.Message)). Delete the file, or run -New -Force."
    }
    # Make sure every current step exists (file written by an older runner)
    foreach ($name in $script:stepOrder) {
        if (-not ($loaded.steps.PSObject.Properties.Name -contains $name)) {
            $loaded.steps | Add-Member -NotePropertyName $name -NotePropertyValue (New-StepData)
        }
    }
    return $loaded
}

function Test-ReleaseInProgress {
    param($State)
    if ($null -eq $State) { return $false }
    $anyStarted = $false
    $allComplete = $true
    foreach ($name in $script:stepOrder) {
        $s = $State.steps.$name.status
        if ($s -ne 'pending') { $anyStarted = $true }
        if ($s -ne 'done' -and $s -ne 'skipped') { $allComplete = $false }
    }
    return ($anyStarted -and -not $allComplete)
}

function Test-StepReady {
    param([string]$StepName)
    $idx = [array]::IndexOf($script:stepOrder, $StepName)
    for ($i = 0; $i -lt $idx; $i++) {
        $prev = $script:stepOrder[$i]
        $s = $script:state.steps.$prev.status
        if ($s -ne 'done' -and $s -ne 'skipped') {
            return "step '$prev' is '$s' - it must be done or skipped first"
        }
    }
    return $true
}

function Assert-CleanTree {
    $dirty = Invoke-Git -Arguments @('status', '--porcelain', '--untracked-files=no')
    Assert-GitOk $dirty 'git status'
    if (@($dirty.Output | Where-Object { $_ }).Count -gt 0) {
        throw 'Working tree has uncommitted changes. Commit or stash them first.'
    }
}

function Reset-LaterSteps {
    # A step that finishes (or is reset by hand) invalidates every step after it.
    param([string]$StepName, [string]$Why)
    $idx = [array]::IndexOf($script:stepOrder, $StepName)
    for ($i = $idx + 1; $i -lt $script:stepOrder.Count; $i++) {
        $n = $script:stepOrder[$i]
        $s = $script:state.steps.$n
        if ($s.status -ne 'pending') {
            $s.status = 'pending'
            $s.timestamp = (Get-Timestamp)
            $s.notes = "reset: $Why"
        }
        if ($n -eq 'test') { $script:state.test = $null }
        if ($n -eq 'publish') { $script:state.publish = $null }
    }
}

function Get-RecentRecordFiles {
    if (-not (Test-Path $script:recordsDir)) { return @() }
    return @(Get-ChildItem -Path $script:recordsDir -Filter '*.json' -File |
        Sort-Object -Property LastWriteTime -Descending |
        Select-Object -First 5)
}

# ===========================================================================
# Status and report
# ===========================================================================
function Show-Status {
    param([switch]$WithRecords)
    Write-Host ''
    if ($null -eq $script:state) {
        Write-Host '  No release in progress. Start one with: .\release-runner.ps1 -New' -ForegroundColor Yellow
    } else {
        $st = $script:state
        Write-Host '  Core release' -ForegroundColor Cyan
        Write-Host "  Started : $($st.started) by $($st.startedBy)"
        if ($st.version) { Write-Host "  Version : $($st.version)" }
        if ($st.zipPath) { Write-Host "  Zip     : $($st.zipPath)" }
        if ($st.zipSha256) { Write-Host "  SHA-256 : $($st.zipSha256)" }
        if ($st.test -and $null -ne $st.test.total) {
            Write-Host "  Tests   : passed $($st.test.passed), failed $($st.test.failed), skipped $($st.test.skipped), total $($st.test.total)"
        }
        Write-Host ''
        foreach ($name in $script:stepOrder) {
            $s = $st.steps.$name
            $color = 'Gray'
            switch ($s.status) {
                'done'    { $color = 'Green' }
                'failed'  { $color = 'Red' }
                'skipped' { $color = 'Yellow' }
                'blocked' { $color = 'Magenta' }
            }
            $line = '  {0,-8} {1,-8} {2}' -f $name, $s.status.ToUpper(), $s.timestamp
            Write-Host $line -ForegroundColor $color
            if ($s.notes) { Write-Host "           $($s.notes)" -ForegroundColor DarkGray }
        }
    }
    Write-Host ''
    Write-Host '  Last release records (releases\)' -ForegroundColor Cyan
    $files = Get-RecentRecordFiles
    if ($files.Count -eq 0) {
        Write-Host '    none yet'
    }
    foreach ($f in $files) {
        Write-Host "    $($f.Name)   $($f.LastWriteTime.ToString('yyyy-MM-dd HH:mm'))"
        if ($WithRecords) {
            $rec = Get-Content -Path $f.FullName -Raw | ConvertFrom-Json
            Write-Host "      commit $($rec.commit)  zip sha256 $($rec.zipSha256)"
            Write-Host "      published $($rec.publishedAt)  recorded by $($rec.recordedBy)"
            if ($rec.test -and $null -ne $rec.test.total) {
                Write-Host "      tests passed $($rec.test.passed), failed $($rec.test.failed), total $($rec.test.total)"
            }
        }
    }
    Write-Host ''
}

# ===========================================================================
# Step handlers. Each returns 'done', 'skipped' or 'pending'; throws on failure.
# Optional text for the step notes goes in $script:stepNote.
# ===========================================================================
function Invoke-StepMerge {
    Write-Host '  Merging origin/dev into main...'

    Assert-CleanTree

    Assert-GitOk (Invoke-Git -Arguments @('fetch', 'origin')) 'git fetch origin'
    Assert-GitOk (Invoke-Git -Arguments @('checkout', 'main')) 'git checkout main'
    Assert-GitOk (Invoke-Git -Arguments @('pull', '--ff-only', 'origin', 'main')) 'git pull --ff-only origin main'

    $diff = Invoke-Git -Arguments @('diff', 'main..origin/dev', '--stat')
    Assert-GitOk $diff 'git diff main..origin/dev'
    if (@($diff.Output | Where-Object { $_ }).Count -eq 0) {
        Write-Host '  No changes between main and origin/dev - nothing to merge' -ForegroundColor Yellow
        $script:stepNote = 'main already contains origin/dev'
        return 'done'
    }

    $merge = Invoke-Git -Arguments @('merge', '--no-edit', 'origin/dev')
    if ($merge.ExitCode -ne 0) {
        $detail = ($merge.Output -join ' ').Trim()
        throw "git merge origin/dev failed (exit $($merge.ExitCode)): $detail. If there are conflicts, resolve and commit them by hand, then -Mark done -Step merge."
    }
    Write-Host '  Merge complete (not pushed)' -ForegroundColor Green
    return 'done'
}

function Invoke-StepBuild {
    $branch = Invoke-Git -Arguments @('rev-parse', '--abbrev-ref', 'HEAD')
    Assert-GitOk $branch 'git rev-parse'
    if (($branch.Output -join '').Trim() -ne 'main') {
        throw "The build must run from main (current branch: $($branch.Output -join ''))"
    }

    Assert-CleanTree

    $buildCoreCmd = Join-Path $script:repoRoot 'scripts\build-core.cmd'
    if (-not (Test-Path $buildCoreCmd)) { throw "build-core.cmd not found at $buildCoreCmd" }

    $namesBefore = @()
    if (Test-Path $script:deployRoot) {
        $namesBefore = @(Get-ChildItem -Path $script:deployRoot -Directory -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
    }
    $buildStart = Get-Date
    Write-Host '  Building core via scripts\build-core.cmd...'
    Write-Host '  This builds the packages, WebApi, CLI, TaskService and the deployment package.' -ForegroundColor DarkGray
    # "call" first, so cmd keeps the quotes PowerShell puts around a path with spaces
    & cmd /c call $buildCoreCmd /nopause | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'build-core.cmd failed' }

    # The new version folder: not there before the build, or a contensive.zip written since the build started
    if (-not (Test-Path $script:deployRoot)) { throw "Deployment root not found: $($script:deployRoot)" }
    $candidates = @(Get-ChildItem -Path $script:deployRoot -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path (Join-Path $_.FullName 'contensive.zip') } |
        Where-Object {
            ($namesBefore -notcontains $_.Name) -or
            ((Get-Item (Join-Path $_.FullName 'contensive.zip')).LastWriteTime -ge $buildStart)
        } |
        Sort-Object -Property { (Get-Item (Join-Path $_.FullName 'contensive.zip')).LastWriteTime } -Descending)
    if ($candidates.Count -eq 0) {
        throw "The build did not produce a new version folder with contensive.zip under $($script:deployRoot)"
    }
    $latest = $candidates[0]

    $version = $latest.Name
    if ($version -notmatch '^\d+\.\d+\.\d+\.\d+$') {
        throw "Version folder '$version' is not YY.M.D.S - a release is built from main with no suffix"
    }
    $zipPath = Join-Path $latest.FullName 'contensive.zip'
    $sha = Get-ZipSha256 -Path $zipPath

    $head = Invoke-Git -Arguments @('rev-parse', 'HEAD')
    Assert-GitOk $head 'git rev-parse HEAD'

    $script:state.version = $version
    $script:state.folder = $latest.FullName
    $script:state.zipPath = $zipPath
    $script:state.zipSha256 = $sha
    $script:state.commit = ($head.Output -join '').Trim()
    $script:state.builtAt = (Get-Timestamp)
    # A new build invalidates any earlier test, publish and record
    Reset-LaterSteps -StepName 'build' -Why 'build was re-run'

    Write-Host "  Built version $version" -ForegroundColor Green
    Write-Host "  Zip SHA-256: $sha" -ForegroundColor DarkGray
    $script:stepNote = "version $version"
    return 'done'
}

function Assert-BuildRecorded {
    if (-not $script:state.version -or -not $script:state.zipPath -or -not $script:state.zipSha256) {
        throw 'No build is recorded in the state. Run the build step first.'
    }
    if (-not (Test-Path $script:state.zipPath)) {
        throw "contensive.zip not found at $($script:state.zipPath)"
    }
    $sha = Get-ZipSha256 -Path $script:state.zipPath
    if ($sha -ne $script:state.zipSha256) {
        throw "contensive.zip changed since the build (SHA-256 $sha, recorded $($script:state.zipSha256)). Run the build step again."
    }
}

function Get-TestSummaries {
    <#
    .SYNOPSIS
        Reads the per-framework summaries from dotnet test output. Handles the default format
        ("Passed!  - Failed: 0, Passed: 5, Skipped: 1, Total: 6") and the normal-verbosity format
        ("Total tests: 6" then "Passed: 5" / "Failed: n" / "Skipped: 1" lines; zero counts are left out).
    #>
    param([string[]]$Lines)
    $summaries = New-Object System.Collections.Generic.List[object]
    $current = $null
    foreach ($line in $Lines) {
        if ($line -match '(Passed!|Failed!)\s+-\s+Failed:\s+(\d+),\s+Passed:\s+(\d+),\s+Skipped:\s+(\d+),\s+Total:\s+(\d+)') {
            $summaries.Add([pscustomobject]@{ failed = [int]$Matches[2]; passed = [int]$Matches[3]; skipped = [int]$Matches[4]; total = [int]$Matches[5] })
            $current = $null
        } elseif ($line -match '^\s*Total tests:\s+(\d+)\s*$') {
            $current = [pscustomobject]@{ failed = 0; passed = 0; skipped = 0; total = [int]$Matches[1] }
            $summaries.Add($current)
        } elseif ($current -and $line -match '^\s*(Passed|Failed|Skipped):\s+(\d+)\s*$') {
            $current.($Matches[1].ToLower()) = [int]$Matches[2]
        } elseif ($current -and $line -match '^\s*Total time:') {
            $current = $null
        }
    }
    return ,$summaries.ToArray()
}

function Invoke-StepTest {
    Assert-BuildRecorded
    $zipPath = $script:state.zipPath

    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    $extractPath = Join-Path ([System.IO.Path]::GetTempPath()) "c5-release-$($script:state.version)"
    if (-not $isAdmin) {
        Write-Host ''
        Write-Host '  upgrade-full.ps1 requires Administrator. Start PowerShell as Administrator and re-run:' -ForegroundColor Yellow
        Write-Host '    .\release-runner.ps1 -Step test' -ForegroundColor DarkGray
        Write-Host ''
        $script:stepNote = 'not elevated - re-run from an Administrator PowerShell'
        return 'pending'
    }

    try {
        if (Test-Path $extractPath) { Remove-Item -Path $extractPath -Recurse -Force }
        Write-Host "  Extracting contensive.zip to $extractPath..."
        Expand-Archive -Path $zipPath -DestinationPath $extractPath -Force

        $upgradePsPath = Join-Path $extractPath 'upgrade-full.ps1'
        if (-not (Test-Path $upgradePsPath)) { throw "upgrade-full.ps1 not found in $extractPath" }

        Write-Host '  Running upgrade-full.ps1 (server upgrade + database upgrade)...'
        & powershell -NoProfile -ExecutionPolicy Bypass -File $upgradePsPath -SourcePath $extractPath | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'upgrade-full.ps1 failed' }
        Write-Host '  Local server upgrade complete' -ForegroundColor Green
    } finally {
        Remove-Item -Path $extractPath -Recurse -Force -ErrorAction SilentlyContinue
    }

    $testProjects = @(Get-ChildItem -Path $script:repoRoot -Filter '*Test*.csproj' -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules)[\\/]' })
    if ($testProjects.Count -eq 0) { throw 'No *Test*.csproj test projects found' }

    $projects = @()
    $sumFailed = 0; $sumPassed = 0; $sumSkipped = 0; $sumTotal = 0
    $countsKnown = $true
    $anyFailed = $false
    $zeroTests = $false
    foreach ($tp in $testProjects) {
        Write-Host "  Running tests: $($tp.Name)..."
        # SkipBotDetectionUpdate: the Processor build would otherwise re-download two tracked data files (dirty tree, and
        # the net48/net10.0 builds race for the same file)
        # console verbosity=normal prints each test as it finishes (progress during a long run)
        $run = Invoke-Native -FilePath 'dotnet' -Arguments @('test', $tp.FullName, '--configuration', 'Release', '-p:SkipBotDetectionUpdate=true', '--logger', 'console;verbosity=normal')
        $failed = $null; $passed = $null; $skipped = $null; $total = $null
        # A multi-target project prints one summary per framework: add them all up
        foreach ($summary in (Get-TestSummaries -Lines $run.Output)) {
            if ($null -eq $total) { $failed = 0; $passed = 0; $skipped = 0; $total = 0 }
            $failed += $summary.failed; $passed += $summary.passed; $skipped += $summary.skipped; $total += $summary.total
            if ($summary.total -eq 0) { $zeroTests = $true; $anyFailed = $true }
        }
        if ($null -eq $total) {
            $countsKnown = $false
        } else {
            $sumFailed += $failed; $sumPassed += $passed; $sumSkipped += $skipped; $sumTotal += $total
        }
        if ($run.ExitCode -ne 0) { $anyFailed = $true }
        if ($null -ne $total -and $total -eq 0) { $anyFailed = $true; $zeroTests = $true }
        $projects += [pscustomobject]@{
            project = $tp.Name; exitCode = $run.ExitCode
            failed = $failed; passed = $passed; skipped = $skipped; total = $total
        }
    }

    $result = [pscustomobject]@{
        projects = $projects
        failed   = $null
        passed   = $null
        skipped  = $null
        total    = $null
        at       = (Get-Timestamp)
    }
    if ($countsKnown) {
        $result.failed = $sumFailed; $result.passed = $sumPassed; $result.skipped = $sumSkipped; $result.total = $sumTotal
    }
    $script:state.test = $result

    if ($zeroTests) { throw 'A test project reported 0 tests - treated as a failure' }
    if ($anyFailed) { throw 'One or more test projects failed' }
    Write-Host '  Tests passed' -ForegroundColor Green
    if ($countsKnown) { $script:stepNote = "passed $sumPassed of $sumTotal" }
    return 'done'
}

function Invoke-StepPublish {
    Assert-BuildRecorded
    $folder = $script:state.folder

    # Only contensive.zip may be uploaded
    $extra = @(Get-ChildItem -Path $folder -Force | Where-Object { $_.Name -ne 'contensive.zip' })
    if ($extra.Count -gt 0) {
        $names = ($extra | ForEach-Object { $_.Name }) -join ', '
        throw "Version folder holds items other than contensive.zip ($names). Remove them, then run publish again."
    }
    if (-not (Get-Command aws -ErrorAction SilentlyContinue)) {
        throw 'AWS CLI (aws) not found on the PATH'
    }
    # The zip being published must be the zip that was tested (unless test was deliberately skipped)
    if ($script:state.steps.test.status -ne 'skipped') {
        $t = $script:state.test
        if ($null -eq $t -or -not $t.at -or -not $script:state.builtAt -or [string]::CompareOrdinal("$($t.at)", "$($script:state.builtAt)") -lt 0) {
            throw 'No test result newer than the build is recorded. Run the test step on this build first.'
        }
    }

    Write-Host "  Version $($script:state.version): $folder -> $($script:s3Target)"
    Write-Host ''
    Write-Host '  Dry run 1: remove everything under current' -ForegroundColor Cyan
    $dry1 = Invoke-Native -FilePath 'aws' -Arguments @('s3', 'rm', '--dryrun', $script:s3Target, '--recursive')
    if ($dry1.ExitCode -ne 0) { throw "aws s3 rm --dryrun failed (exit $($dry1.ExitCode))" }

    Write-Host ''
    Write-Host '  Dry run 2: copy the version folder to current' -ForegroundColor Cyan
    $dry2 = Invoke-Native -FilePath 'aws' -Arguments @('s3', 'cp', '--dryrun', $folder, $script:s3Target, '--recursive')
    if ($dry2.ExitCode -ne 0) { throw "aws s3 cp --dryrun failed (exit $($dry2.ExitCode))" }

    Write-Host ''
    if (-not (Read-Confirm 'Upload to s3://contensive/current? (y/N)')) {
        Write-Host '  Upload declined. Nothing was changed.' -ForegroundColor Yellow
        $script:stepNote = 'upload declined'
        return 'pending'
    }

    # The zip must still be the one shown in the dry run
    Assert-BuildRecorded

    # Order is rm, then cp, as in etc\s3-deploy-NOT-ELEVATED.cmd.
    # RISK: if the cp fails after the rm, s3://contensive/current is left empty.
    # Uploading under the version first (then switching current) would avoid that; undecided (Jay).
    Write-Host '  Removing the old files from current...'
    $rm = Invoke-Native -FilePath 'aws' -Arguments @('s3', 'rm', $script:s3Target, '--recursive')
    if ($rm.ExitCode -ne 0) { throw "aws s3 rm failed (exit $($rm.ExitCode)). s3://contensive/current may be partly emptied." }

    Write-Host '  Uploading...'
    $cp = Invoke-Native -FilePath 'aws' -Arguments @('s3', 'cp', $folder, $script:s3Target, '--recursive')
    if ($cp.ExitCode -ne 0) { throw "aws s3 cp failed (exit $($cp.ExitCode)). s3://contensive/current may be EMPTY - upload again now." }

    $script:state.publish = [pscustomobject]@{
        at   = (Get-Timestamp)
        user = "$env:USERNAME"
    }

    Write-Host '  Files now in current:'
    $ls = Invoke-Native -FilePath 'aws' -Arguments @('s3', 'ls', $script:s3Target, '--recursive')
    if ($ls.ExitCode -ne 0) {
        Write-Host "  WARNING: aws s3 ls failed (exit $($ls.ExitCode)). The upload succeeded; check s3://contensive/current by hand." -ForegroundColor Yellow
        $script:stepNote = 'uploaded; final aws s3 ls failed - check by hand'
    }
    Write-Host '  Published' -ForegroundColor Green
    return 'done'
}

function Invoke-StepRecord {
    if (-not $script:state.version) { throw 'No version recorded. Run the build step first.' }
    $version = $script:state.version
    $tag = "v$version"

    $branch = Invoke-Git -Arguments @('rev-parse', '--abbrev-ref', 'HEAD')
    Assert-GitOk $branch 'git rev-parse'
    if (($branch.Output -join '').Trim() -ne 'main') { throw 'The record must be committed on main' }

    Assert-CleanTree

    $head = Invoke-Git -Arguments @('rev-parse', 'HEAD')
    Assert-GitOk $head 'git rev-parse HEAD'
    $mainSha = ($head.Output -join '').Trim()
    $alreadyCommitted = $false
    if ($script:state.commit -and $mainSha -ne $script:state.commit) {
        # Allow a retry after this step already committed the record on top of the built commit
        $parent = Invoke-Git -Arguments @('rev-parse', 'HEAD~1')
        $subject = Invoke-Git -Arguments @('log', '-1', '--format=%s')
        if ($parent.ExitCode -eq 0 -and ($parent.Output -join '').Trim() -eq $script:state.commit -and ($subject.Output -join '').Trim() -eq "Release $version") {
            $alreadyCommitted = $true
            $mainSha = $script:state.commit
        } else {
            throw "main has moved since the build (HEAD $mainSha, built $($script:state.commit)). Build again."
        }
    }

    $recordPath = Join-Path $script:recordsDir "$version.json"
    if (-not $alreadyCommitted) {
        $record = [ordered]@{
            version     = $version
            commit      = $mainSha
            zipSha256   = $script:state.zipSha256
            test        = $script:state.test
            publishedAt = $(if ($script:state.publish) { $script:state.publish.at } else { $null })
            recordedAt  = (Get-Timestamp)
            recordedBy  = "$env:USERNAME"
        }
        Write-TextFile -Path $recordPath -Text ($record | ConvertTo-Json -Depth 8)
        Write-Host "  Wrote releases\$version.json"

        Assert-GitOk (Invoke-Git -Arguments @('add', '-f', '--', "releases/$version.json")) 'git add'
        Assert-GitOk (Invoke-Git -Arguments @('commit', '-m', "Release $version", '--', "releases/$version.json")) 'git commit'
    }

    $existing = Invoke-Git -Arguments @('rev-parse', '--verify', '--quiet', "refs/tags/$tag")
    if ($existing.ExitCode -eq 0) {
        $tagTarget = Invoke-Git -Arguments @('rev-parse', "$tag^{commit}")
        $newHead = Invoke-Git -Arguments @('rev-parse', 'HEAD')
        if (($tagTarget.Output -join '').Trim() -ne ($newHead.Output -join '').Trim()) {
            throw "Tag $tag already exists on a different commit"
        }
        Write-Host "  Tag $tag already exists on this commit"
    } else {
        Assert-GitOk (Invoke-Git -Arguments @('tag', $tag)) "git tag $tag"
        Write-Host "  Tagged $tag"
    }

    Write-Host ''
    if (Read-Confirm "Push main and tag $tag to origin? (y/N)") {
        Assert-GitOk (Invoke-Git -Arguments @('push', 'origin', 'main')) 'git push origin main'
        Assert-GitOk (Invoke-Git -Arguments @('push', 'origin', $tag)) "git push origin $tag"
        Write-Host '  Pushed main and tag' -ForegroundColor Green
        $script:stepNote = "committed, tagged $tag and pushed"
    } else {
        Write-Host '  Not pushed. To push later:' -ForegroundColor Yellow
        Write-Host "    git push origin main" -ForegroundColor DarkGray
        Write-Host "    git push origin $tag" -ForegroundColor DarkGray
        $script:stepNote = "committed and tagged $tag, NOT pushed"
    }
    return 'done'
}

# ===========================================================================
# Step dispatcher
# ===========================================================================
function Invoke-ReleaseStep {
    param([string]$StepName)

    $ready = Test-StepReady -StepName $StepName
    if ($ready -ne $true) {
        Write-Host "  BLOCKED: cannot run '$StepName' - $ready" -ForegroundColor Magenta
        return 'blocked'
    }

    Write-Host "== $StepName ==" -ForegroundColor Cyan
    $script:stepNote = ''
    $stepData = $script:state.steps.$StepName
    $result = 'failed'
    try {
        switch ($StepName) {
            'merge'   { $result = Invoke-StepMerge }
            'build'   { $result = Invoke-StepBuild }
            'test'    { $result = Invoke-StepTest }
            'publish' { $result = Invoke-StepPublish }
            'record'  { $result = Invoke-StepRecord }
        }
        $stepData.status = $result
        $stepData.notes = $script:stepNote
        if ($result -eq 'done') { Reset-LaterSteps -StepName $StepName -Why "'$StepName' was run again" }
    } catch {
        Write-Host "  ERROR: $($_.Exception.Message)" -ForegroundColor Red
        $result = 'failed'
        $stepData.status = 'failed'
        $stepData.notes = $_.Exception.Message
    }
    $stepData.timestamp = (Get-Timestamp)
    Save-State
    return $result
}

# ===========================================================================
# Main
# ===========================================================================
if ($Force -and -not $New) { Write-Host '-Force only works with -New.' -ForegroundColor Red; exit 1 }
if ($Reason -and -not $Mark) { Write-Host '-Reason only works with -Mark.' -ForegroundColor Red; exit 1 }

if ($New) {
    $existingState = $null
    try {
        $existingState = Read-State
    } catch {
        if (-not $Force) {
            Write-Host $_.Exception.Message -ForegroundColor Red
            exit 1
        }
    }
    if ((Test-ReleaseInProgress -State $existingState) -and -not $Force) {
        Write-Host 'A release is in progress. Finish it, or start over with -New -Force.' -ForegroundColor Red
        $script:state = $existingState
        Show-Status
        exit 1
    }
    $script:state = New-ReleaseState
    Save-State
    Write-Host 'New release started.' -ForegroundColor Green
    Show-Status
    exit 0
}

try {
    $script:state = Read-State
} catch {
    Write-Host $_.Exception.Message -ForegroundColor Red
    exit 1
}

if ($Report) {
    Show-Status -WithRecords
    exit 0
}

if ($Mark) {
    if (-not $Step) { Write-Host '-Mark needs -Step <name>.' -ForegroundColor Red; exit 1 }
    if ($null -eq $script:state) { Write-Host 'No release in progress. Start one with -New.' -ForegroundColor Red; exit 1 }
    $s = $script:state.steps.$Step
    $s.status = $Mark
    $s.timestamp = (Get-Timestamp)
    $note = "marked $Mark by $env:USERNAME"
    if ($Reason) { $note = "${note}: $Reason" }
    $s.notes = $note
    if ($Mark -eq 'pending' -or $Mark -eq 'failed') {
        Reset-LaterSteps -StepName $Step -Why "'$Step' was marked $Mark"
    }
    Save-State
    Write-Host "Step '$Step' marked $Mark." -ForegroundColor Green
    Show-Status
    exit 0
}

if ($Status -or (-not $Step -and -not $Retry -and -not $Run)) {
    Show-Status
    exit 0
}

if ($null -eq $script:state) {
    Write-Host 'No release in progress. Start one with: .\release-runner.ps1 -New' -ForegroundColor Red
    exit 1
}

if ($Step) {
    $s = $script:state.steps.$Step
    if ($s.status -eq 'failed' -and -not $Retry) {
        Write-Host "Step '$Step' failed last time: $($s.notes)" -ForegroundColor Red
        Write-Host 'Fix the cause, then run it again with -Retry.' -ForegroundColor Red
        exit 1
    }
    if ($s.status -eq 'done' -or $s.status -eq 'skipped') {
        Write-Host "Step '$Step' is already $($s.status). To run it again: -Mark pending -Step $Step" -ForegroundColor Yellow
        exit 0
    }
    if ($s.status -eq 'failed' -and $Retry) {
        $s.status = 'pending'; $s.notes = ''
    }
    $outcome = Invoke-ReleaseStep -StepName $Step
    Show-Status
    if ($outcome -eq 'done' -or $outcome -eq 'skipped') { exit 0 }
    exit 1
}

# -Run (or -Retry) with no -Step: run all remaining steps in order, stop at the first that does not finish
foreach ($name in $script:stepOrder) {
    $s = $script:state.steps.$name
    if ($s.status -eq 'done' -or $s.status -eq 'skipped') { continue }
    if ($s.status -eq 'failed') {
        if ($Retry) {
            $s.status = 'pending'; $s.notes = ''
        } else {
            Write-Host "Step '$name' failed last time: $($s.notes)" -ForegroundColor Red
            Write-Host 'Fix the cause, then run again with -Retry.' -ForegroundColor Red
            Show-Status
            exit 1
        }
    }
    $outcome = Invoke-ReleaseStep -StepName $name
    if ($outcome -ne 'done' -and $outcome -ne 'skipped') {
        Show-Status
        exit 1
    }
}
Write-Host 'All steps finished.' -ForegroundColor Green
Show-Status
exit 0
