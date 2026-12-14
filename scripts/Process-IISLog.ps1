<#
.SYNOPSIS
    Processes an IIS log file to extract malicious URL patterns and updates the master pattern list.

.DESCRIPTION
    Uses a two-tier detection approach:
    - Tier 1: Known malicious patterns (seed list). A single hit marks the IP as malicious.
    - Tier 2: All other paths requested by malicious IPs become candidate patterns.

    Static asset URLs and the root path "/" are excluded.
    New patterns are deduplicated against the existing master list.

.PARAMETER LogFile
    Path to the IIS log file to process.

.PARAMETER MasterListPath
    Path to the master pattern list. Defaults to etc/securityUrlPatterns.txt relative to the repo root.

.EXAMPLE
    .\scripts\Process-IISLog.ps1 -LogFile "C:\iislogs\u_ex241213.log"
#>

param(
    [Parameter(Mandatory = $true)]
    [string]$LogFile,

    [Parameter(Mandatory = $false)]
    [string]$MasterListPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# --- Resolve repo root and master list path ---
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
$repoRoot = Split-Path -Parent $scriptDir

if (-not $MasterListPath) {
    $MasterListPath = Join-Path $repoRoot "etc\securityUrlPatterns.txt"
}

if (-not (Test-Path $LogFile)) {
    Write-Error "IIS log file not found: $LogFile"
    exit 1
}

# --- Static asset extensions to exclude ---
$staticExtensions = @(
    ".css", ".js", ".jpg", ".jpeg", ".png", ".gif", ".svg", ".ico",
    ".woff", ".woff2", ".ttf", ".eot", ".map", ".webp", ".avif",
    ".mp4", ".mp3", ".webm", ".pdf", ".zip", ".gz", ".br",
    ".bmp", ".tif", ".tiff", ".swf", ".flv", ".avi", ".mov",
    ".less", ".scss", ".ts", ".coffee", ".min.js", ".min.css"
)

# --- Tier 1 seed patterns ---
# These are hardcoded known-malicious patterns. A single hit flags the IP.

$tier1PathPatterns = @(
    "/.env", "/.git", "/.svn", "/.htaccess", "/.htpasswd", "/.aws", "/.docker",
    "/.vscode", "/.ssh", "/web.config",
    "/wp-admin", "/wp-login.php", "/wp-content", "/wp-includes", "/xmlrpc.php",
    "/wp-cron.php", "/wp-config", "/wp-json",
    ".php", "/phpmyadmin", "/myadmin", "/pma",
    "/cgi-bin", "/shell", "/cmd", "/eval", "/exec", "/system",
    "/admin/config", "/administrator", "/jenkins", "/actuator", "/swagger", "/graphql",
    "/mysql", "/postgres", "/mongodb", "/redis", "/elasticsearch",
    "/server-status", "/server-info",
    "/vendor", "/node_modules", "/backup", "/dump", "/debug", "/tmp",
    "/telescope", "/elfinder", "/filemanager", "/console", "/solr",
    "/autodiscover", "/ecp", "/owa", "/remote",
    "/config.json", "/package.json", "/composer.json", "/Dockerfile",
    "/.dockerenv", "/robots.txt.bak", "/sitemap.xml.bak",
    "../", "..\"
)

$tier1UrlPatterns = @(
    "union+select", "union%20select", "select+from", "1=1", "' or '", "; drop ",
    "information_schema", "<script", "javascript:", "onerror=", "onload=", "alert(",
    "; ls", "; cat", "| cat", "`$(", "../", "..%2f", "..%5c"
)

$tier1UserAgentPatterns = @(
    "nikto", "sqlmap", "nmap", "masscan", "zgrab", "nuclei",
    "dirbuster", "gobuster", "wfuzz", "ffuf", "havij", "w3af",
    "acunetix", "nessus", "openvas"
)

# --- Parse IIS log ---
Write-Host "Parsing IIS log: $LogFile"

$fieldNames = @()
$ipRequests = @{} # IP -> list of {path, query, userAgent}

$lineCount = 0
foreach ($line in [System.IO.File]::ReadLines($LogFile)) {
    # Parse #Fields header
    if ($line.StartsWith("#Fields:")) {
        $fieldNames = ($line -replace "^#Fields:\s*", "") -split "\s+"
        continue
    }
    # Skip other comment lines
    if ($line.StartsWith("#") -or [string]::IsNullOrWhiteSpace($line)) {
        continue
    }
    if ($fieldNames.Count -eq 0) {
        continue
    }

    $lineCount++
    $values = $line -split "\s+"
    if ($values.Count -lt $fieldNames.Count) {
        continue
    }

    # Build field lookup
    $fields = @{}
    for ($i = 0; $i -lt $fieldNames.Count; $i++) {
        $fields[$fieldNames[$i]] = $values[$i]
    }

    $clientIp = if ($fields.ContainsKey("c-ip")) { $fields["c-ip"] } else { $null }
    $uriStem = if ($fields.ContainsKey("cs-uri-stem")) { $fields["cs-uri-stem"] } else { $null }
    $uriQuery = if ($fields.ContainsKey("cs-uri-query")) { $fields["cs-uri-query"] } else { "-" }
    $userAgent = if ($fields.ContainsKey("cs(User-Agent)")) { $fields["cs(User-Agent)"] } else { "-" }

    if (-not $clientIp -or -not $uriStem) {
        continue
    }

    # Normalize
    $uriStem = $uriStem.ToLowerInvariant()
    if ($uriQuery -eq "-") { $uriQuery = "" } else { $uriQuery = $uriQuery.ToLowerInvariant() }
    if ($userAgent -eq "-") { $userAgent = "" } else { $userAgent = $userAgent.ToLowerInvariant() }

    if (-not $ipRequests.ContainsKey($clientIp)) {
        $ipRequests[$clientIp] = [System.Collections.Generic.List[PSCustomObject]]::new()
    }
    $ipRequests[$clientIp].Add([PSCustomObject]@{
        Path      = $uriStem
        Query     = $uriQuery
        UserAgent = $userAgent
    })
}

Write-Host "Parsed $lineCount log entries from $($ipRequests.Count) unique IPs"

# --- Tier 1: Identify malicious IPs ---
$maliciousIps = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

foreach ($ip in $ipRequests.Keys) {
    $isMalicious = $false
    foreach ($req in $ipRequests[$ip]) {
        if ($isMalicious) { break }
        # Check path patterns
        foreach ($pattern in $tier1PathPatterns) {
            if ($req.Path.Contains($pattern)) {
                $isMalicious = $true
                break
            }
        }
        if ($isMalicious) { break }
        # Check URL (query string) patterns
        if ($req.Query) {
            foreach ($pattern in $tier1UrlPatterns) {
                if ($req.Query.Contains($pattern)) {
                    $isMalicious = $true
                    break
                }
            }
        }
        if ($isMalicious) { break }
        # Check user-agent patterns
        if ($req.UserAgent) {
            foreach ($pattern in $tier1UserAgentPatterns) {
                if ($req.UserAgent.Contains($pattern)) {
                    $isMalicious = $true
                    break
                }
            }
        }
    }
    if ($isMalicious) {
        [void]$maliciousIps.Add($ip)
    }
}

Write-Host "Identified $($maliciousIps.Count) malicious IPs (Tier 1)"

# --- Helper: check if path is a static asset ---
function Test-StaticAsset([string]$path) {
    foreach ($ext in $staticExtensions) {
        if ($path.EndsWith($ext)) {
            return $true
        }
    }
    return $false
}

# --- Tier 2: Collect candidate patterns from malicious IPs ---
$candidatePatterns = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

foreach ($ip in $maliciousIps) {
    foreach ($req in $ipRequests[$ip]) {
        $path = $req.Path
        # Exclude root path
        if ($path -eq "/") { continue }
        # Exclude static assets
        if (Test-StaticAsset $path) { continue }
        # Add as path pattern (skip if longer than 255 chars — db column limit)
        if ($path.Length -le 255) {
            [void]$candidatePatterns.Add("path`t$path")
        }

        # If query string has content, add as url pattern (skip if too long)
        if ($req.Query) {
            $fullUrl = "$path`?$($req.Query)"
            if ($fullUrl.Length -le 255) {
                [void]$candidatePatterns.Add("url`t$fullUrl")
            }
        }
    }
}

Write-Host "Collected $($candidatePatterns.Count) candidate patterns from malicious IPs"

# --- Load existing master list ---
$existingPatterns = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
$commentLines = [System.Collections.Generic.List[string]]::new()
# Also index patterns by matchTarget for substring checking
$existingByTarget = @{}  # matchTarget -> List[string] of pattern values

if (Test-Path $MasterListPath) {
    foreach ($line in [System.IO.File]::ReadLines($MasterListPath)) {
        if ($line.StartsWith("#") -or [string]::IsNullOrWhiteSpace($line)) {
            $commentLines.Add($line)
        }
        else {
            $trimmed = $line.Trim()
            [void]$existingPatterns.Add($trimmed)
            $parts = $trimmed.Split("`t", 2)
            if ($parts.Count -ge 2) {
                $mt = $parts[0]
                $val = $parts[1]
                if (-not $existingByTarget.ContainsKey($mt)) {
                    $existingByTarget[$mt] = [System.Collections.Generic.List[string]]::new()
                }
                $existingByTarget[$mt].Add($val)
            }
        }
    }
    Write-Host "Loaded $($existingPatterns.Count) existing patterns from master list"
}
else {
    Write-Host "No existing master list found, creating new one"
}

# --- Deduplicate and merge ---
$newPatterns = [System.Collections.Generic.List[string]]::new()
$skippedSubstring = 0

foreach ($candidate in $candidatePatterns) {
    if ($existingPatterns.Contains($candidate)) { continue }
    #
    # -- check if an existing broader pattern already covers this candidate
    # e.g., existing "path<tab>.php" covers candidate "path<tab>/hack.php"
    $parts = $candidate.Split("`t", 2)
    if ($parts.Count -ge 2) {
        $mt = $parts[0]
        $val = $parts[1]
        $coveredByExisting = $false
        if ($existingByTarget.ContainsKey($mt)) {
            foreach ($existing in $existingByTarget[$mt]) {
                if ($existing.Length -lt $val.Length -and $val.Contains($existing)) {
                    $coveredByExisting = $true
                    break
                }
            }
        }
        if ($coveredByExisting) {
            $skippedSubstring++
            continue
        }
    }
    $newPatterns.Add($candidate)
    [void]$existingPatterns.Add($candidate)
    if ($parts.Count -ge 2) {
        $existingByTarget[$parts[0]].Add($parts[1])
    }
}

Write-Host "Adding $($newPatterns.Count) new patterns (after deduplication, $skippedSubstring skipped as substrings of existing patterns)"

if ($newPatterns.Count -eq 0) {
    Write-Host "No new patterns to add. Master list is up to date."
    exit 0
}

# --- Write updated master list ---
# Preserve comment header, then write all patterns sorted
$allPatterns = [System.Collections.Generic.List[string]]::new($existingPatterns)
$allPatterns.Sort([System.StringComparer]::OrdinalIgnoreCase)

$output = [System.Text.StringBuilder]::new()
foreach ($commentLine in $commentLines) {
    [void]$output.AppendLine($commentLine)
}
foreach ($pattern in $allPatterns) {
    [void]$output.AppendLine($pattern)
}

[System.IO.File]::WriteAllText($MasterListPath, $output.ToString())

Write-Host ""
Write-Host "=== Summary ==="
Write-Host "New patterns added: $($newPatterns.Count)"
Write-Host "Total patterns:     $($existingPatterns.Count)"
Write-Host "Master list:        $MasterListPath"
Write-Host ""
Write-Host "New patterns:"
foreach ($p in ($newPatterns | Sort-Object)) {
    Write-Host "  + $p"
}
