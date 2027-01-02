#Requires -RunAsAdministrator
# iis-preload-upgrade.ps1
# Configures IIS preload, application initialization, rewrite rules, and folder access
# for a Contensive site. Run as Administrator.
#
# Fixes these serverdiagnostics warnings:
#   - site Preload Enabled is [false], expected [true]
#   - doAppInitAfterRestart is [false], expected [true]
#   - the home page is not set to load at startup (applicationInitialization)
#   - WebRewrite.config rule [BlockPathTraversal] is missing or off
#   - WebRewrite.config rule [forward http to https] is missing or off
#   - folder access is open to Everyone, BUILTIN\Users

$appPoolName = Read-Host "Enter the IIS Application Pool name"
$siteName = Read-Host "Enter the IIS Site name (e.g., Default Web Site)"
$domain = Read-Host "Enter the site domain for warm-up (e.g., www.yourdomain.com)"
$defaultPath = "D:\inetpub\$siteName\www"
$sitePath = Read-Host "Enter the site www folder path (default: $defaultPath)"
if ([string]::IsNullOrWhiteSpace($sitePath)) {
    $sitePath = $defaultPath
}

$appcmd = "$env:SystemRoot\System32\inetsrv\appcmd.exe"

# ============================================================
# 1. Install Application Initialization feature if missing
# ============================================================
Write-Host "`n[1/6] Installing IIS Application Initialization feature..." -ForegroundColor Cyan
& dism /online /enable-feature /featurename:IIS-ApplicationInit /all /norestart /quiet

# ============================================================
# 2. App pool: AlwaysRunning, no idle timeout
# ============================================================
Write-Host "[2/6] Configuring app pool '$appPoolName'..." -ForegroundColor Cyan
& $appcmd set apppool /apppool.name:"$appPoolName" /startMode:AlwaysRunning /processModel.idleTimeout:00:00:00

# ============================================================
# 3. Site preload enabled
# ============================================================
Write-Host "[3/6] Enabling site preload..." -ForegroundColor Cyan
& $appcmd set app /app.name:"$siteName/" /preloadEnabled:true

# ============================================================
# 4. Application Initialization: doAppInitAfterRestart + home page warm-up in applicationHost.config
# ============================================================
Write-Host "[4/6] Configuring application initialization..." -ForegroundColor Cyan

# Remove any existing entry from site web.config (ignore errors)
& $appcmd clear config "$siteName" -section:system.webServer/applicationInitialization /commit:site 2>$null

# Remove any existing entry from applicationHost.config (ignore errors if none exists)
& $appcmd set config "$siteName" -section:system.webServer/applicationInitialization /-"[initializationPage='/']" /commit:apphost 2>$null

# Add the correct entry to applicationHost.config
& $appcmd set config "$siteName" -section:system.webServer/applicationInitialization /doAppInitAfterRestart:true /+"[initializationPage='/',hostName='$domain']" /commit:apphost

# ============================================================
# 5. WebRewrite.config rules
# ============================================================
Write-Host "[5/6] Configuring WebRewrite.config rules..." -ForegroundColor Cyan

if (-not (Test-Path $sitePath)) {
    Write-Host "  WARNING: Site path '$sitePath' does not exist. Skipping WebRewrite.config." -ForegroundColor Red
} else {
    $rewriteConfig = Join-Path $sitePath "WebRewrite.config"

    if (-not (Test-Path $rewriteConfig)) {
        # Create WebRewrite.config with all required rules
        $rewriteContent = @'
<rules>
	<rule name="BlockPathTraversal" stopProcessing="true">
		<match url=".*" />
		<conditions>
			<add input="{REQUEST_URI}" pattern="\.\." />
		</conditions>
		<action type="AbortRequest" />
	</rule>
	<rule name="forward http to https" enabled="true" stopProcessing="false">
		<match url="(.*)" />
		<conditions>
			<add input="{HTTP_USER_AGENT}" negate="true" pattern="^IIS Application Initialization (Preload|Warmup)$" />
			<add input="{HTTPS}" pattern="^OFF$" />
		</conditions>
		<action type="Redirect" url="https://{HTTP_HOST}{REQUEST_URI}" appendQueryString="false" />
	</rule>
	<rule name="Remove trailing slash" enabled="true" stopProcessing="false">
		<match url="(.*)/$" />
		<conditions logicalGrouping="MatchAll" trackAllCaptures="false">
			<add input="{REQUEST_FILENAME}" matchType="IsFile" negate="true" />
			<add input="{REQUEST_FILENAME}" matchType="IsDirectory" negate="true" />
		</conditions>
		<action type="Redirect" url="{R:1}" redirectType="Permanent" />
	</rule>
</rules>
'@
        Set-Content -Path $rewriteConfig -Value $rewriteContent -Encoding UTF8
        Write-Host "  Created $rewriteConfig" -ForegroundColor Yellow
    } else {
        # File exists - check and fix individual rules
        [xml]$xml = Get-Content $rewriteConfig
        $modified = $false

        # -- BlockPathTraversal rule --
        $blockRule = $xml.rules.rule | Where-Object { $_.name -eq "BlockPathTraversal" }
        if (-not $blockRule) {
            Write-Host "  Adding BlockPathTraversal rule..." -ForegroundColor Yellow
            $fragment = @'
<rule name="BlockPathTraversal" stopProcessing="true">
    <match url=".*" />
    <conditions>
        <add input="{REQUEST_URI}" pattern="\.\." />
    </conditions>
    <action type="AbortRequest" />
</rule>
'@
            $newNode = $xml.CreateDocumentFragment()
            $newNode.InnerXml = $fragment
            $xml.rules.PrependChild($newNode) | Out-Null
            $modified = $true
        } elseif ($blockRule.enabled -eq "false") {
            Write-Host "  Enabling BlockPathTraversal rule..." -ForegroundColor Yellow
            $blockRule.SetAttribute("enabled", "true")
            $modified = $true
        }

        # -- forward http to https rule --
        $httpsRule = $xml.rules.rule | Where-Object { $_.name -eq "forward http to https" }
        if (-not $httpsRule) {
            Write-Host "  Adding 'forward http to https' rule..." -ForegroundColor Yellow
            $fragment = @'
<rule name="forward http to https" enabled="true" stopProcessing="false">
    <match url="(.*)" />
    <conditions>
        <add input="{HTTP_USER_AGENT}" negate="true" pattern="^IIS Application Initialization (Preload|Warmup)$" />
        <add input="{HTTPS}" pattern="^OFF$" />
    </conditions>
    <action type="Redirect" url="https://{HTTP_HOST}{REQUEST_URI}" appendQueryString="false" />
</rule>
'@
            $newNode = $xml.CreateDocumentFragment()
            $newNode.InnerXml = $fragment
            $blockNode = $xml.rules.rule | Where-Object { $_.name -eq "BlockPathTraversal" } | Select-Object -First 1
            if ($blockNode) {
                $xml.rules.InsertAfter($newNode, $blockNode) | Out-Null
            } else {
                $xml.rules.PrependChild($newNode) | Out-Null
            }
            $modified = $true
        } else {
            if ($httpsRule.enabled -eq "false") {
                Write-Host "  Enabling 'forward http to https' rule..." -ForegroundColor Yellow
                $httpsRule.SetAttribute("enabled", "true")
                $modified = $true
            }
            # Ensure the preload skip condition exists so IIS warm-up is not redirected
            $hasPreloadSkip = $httpsRule.conditions.add | Where-Object { $_.pattern -match "IIS Application Initialization" }
            if (-not $hasPreloadSkip) {
                Write-Host "  Adding IIS preload skip condition to 'forward http to https' rule..." -ForegroundColor Yellow
                $conditionEl = $xml.CreateElement("add")
                $conditionEl.SetAttribute("input", "{HTTP_USER_AGENT}")
                $conditionEl.SetAttribute("negate", "true")
                $conditionEl.SetAttribute("pattern", '^IIS Application Initialization (Preload|Warmup)$')
                $httpsRule.conditions.PrependChild($conditionEl) | Out-Null
                $modified = $true
            }
        }

        if ($modified) {
            $xml.Save($rewriteConfig)
            Write-Host "  Updated $rewriteConfig" -ForegroundColor Yellow
        } else {
            Write-Host "  WebRewrite.config rules already configured" -ForegroundColor Green
        }
    }
}

# ============================================================
# 6. Folder access
# ============================================================
Write-Host "[6/6] Restricting folder access..." -ForegroundColor Cyan
& cc -a $siteName --folderaccess limit

# ============================================================
# Summary
# ============================================================
Write-Host "`nConfiguration complete:" -ForegroundColor Green
Write-Host "  - App pool '$appPoolName' set to AlwaysRunning with no idle timeout"
Write-Host "  - Site '$siteName' preload enabled"
Write-Host "  - applicationHost.config: initializationPage='/' hostName='$domain'"
Write-Host "  - WebRewrite.config: BlockPathTraversal and forward http to https verified"
Write-Host "  - Folder access restricted via cc --folderaccess limit"
