rem ==============================================================
rem
rem Build and publish all .NET 10.0 projects (WebApi, CLI, TaskService)
rem Must be run from the project's git\project\scripts folder
rem run >build-core [/nopause] [/version YY.M.D.S]
rem
rem Options:
rem   /nopause         - Skip pause on error (for CI/CD)
rem   /version X.Y.Z.N - Override automatic version (for hotfixes)
rem                      Example: build-core /version 24.10.15.12345
rem
@echo off
setlocal
cls

rem Repo root comes from this script's own location, never a hard-coded path.
rem Set before the argument loop: shift changes %0 and so %~dp0.
cd /d "%~dp0"
for %%I in ("%~dp0..") do set "repoRoot=%%~fI"

rem Check for /nopause flag and custom version override
set PAUSE_ON_ERROR=1
set CUSTOM_VERSION=

:parse_args
if "%1"=="" goto args_done
if "%1"=="/nopause" (
   set PAUSE_ON_ERROR=0
   shift
   goto parse_args
)
if "%1"=="/version" (
   set CUSTOM_VERSION=%2
   shift
   shift
   goto parse_args
)
shift
goto parse_args
:args_done

@echo +++++++++++++++++++++++++++++
@echo .NET 10.0 Core Build and Publish
@echo +++++++++++++++++++++++++++++

cd /d "%repoRoot%\scripts"

if not exist "%repoRoot%\source" (
   set "failStep=source folder not found under %repoRoot%"
   goto buildFailed
)

rem Setup deployment folder with date-based version (YY.M.D.S where S = seconds/2)
rem Use PowerShell for reliable date/time parsing (matches contensive-build.psm1)
rem Override with /version flag for hotfixes: build-core /version 24.10.15.12345
set deploymentFolderRoot=C:\Deployments\Contensive5-Core\

if not "%CUSTOM_VERSION%"=="" (
   set versionNumber=%CUSTOM_VERSION%
   @echo.
   @echo Using custom version: %CUSTOM_VERSION%
   @echo.
) else (
   for /f "delims=" %%v in ('powershell -NoProfile -Command "$n=Get-Date;$s=[int][math]::Floor(($n.Hour*3600+$n.Minute*60+$n.Second)/2);$base='{0}.{1}.{2}.{3}' -f ($n.Year-2000),$n.Month,$n.Day,$s;$branch='';try{$branch=(git rev-parse --abbrev-ref HEAD 2>$null)}catch{};if($branch -and $branch -ne 'main' -and $branch -ne 'master'){$suffix=$branch -replace '[^a-zA-Z0-9-]','-';\"$base-$suffix\"}else{$base}"') do set versionNumber=%%v
)

rem Extract numeric-only version (strip pre-release suffix) for AssemblyVersion/FileVersion
for /f "tokens=1 delims=-" %%n in ("%versionNumber%") do set numericVersion=%%n

rem Temp NuGet staging folder holds only the packages from this build.
rem The iisDefaultSite restore uses this as its sole Contensive package source,
rem eliminating version ambiguity regardless of branch name or prerelease suffix.
rem Both NuGet folders live outside the version folder so they never reach contensive.zip.
set nugetWorkFolder=%deploymentFolderRoot%_nuget\%versionNumber%
set NuGetStagingFolder=%nugetWorkFolder%\NugetStaging
set NuGetPackFolder=%nugetWorkFolder%\Nuget

rem Never build into an existing version folder: leftovers would be swept into the zip.
if exist "%deploymentFolderRoot%%versionNumber%" (
   echo.
   echo FAILURE the version folder %deploymentFolderRoot%%versionNumber% already exists.
   echo Delete it, or build with a new version.
   if %PAUSE_ON_ERROR%==1 pause
   exit /b 1
)
rem the NuGet work folder is rebuilt from scratch
rd /s /q "%nugetWorkFolder%" 2>nul

md "%deploymentFolderRoot%%versionNumber%"

@echo.
@echo Version: %versionNumber%
@echo Deploy to: %deploymentFolderRoot%%versionNumber%
@echo.

rem ==============================================================
rem
rem clean build folders
rem

@echo on

del /s /q "..\source\WebApi\bin" 2>nul
rd /s /q "..\source\WebApi\bin" 2>nul

del /s /q "..\source\WebApi\obj" 2>nul
rd /s /q "..\source\WebApi\obj" 2>nul

del /s /q "..\source\Cli\bin" 2>nul
rd /s /q "..\source\Cli\bin" 2>nul

del /s /q "..\source\Cli\obj" 2>nul
rd /s /q "..\source\Cli\obj" 2>nul

del /s /q "..\source\TaskService\bin" 2>nul
rd /s /q "..\source\TaskService\bin" 2>nul

del /s /q "..\source\TaskService\obj" 2>nul
rd /s /q "..\source\TaskService\obj" 2>nul

del /s /q "..\source\IisUtil\bin" 2>nul
rd /s /q "..\source\IisUtil\bin" 2>nul

del /s /q "..\source\IisUtil\obj" 2>nul
rd /s /q "..\source\IisUtil\obj" 2>nul

del /s /q "..\source\CPBase\obj" 2>nul
rd /s /q "..\source\CPBase\obj" 2>nul

del /s /q "..\source\Models\bin" 2>nul
rd /s /q "..\source\Models\bin" 2>nul

del /s /q "..\source\Models\obj" 2>nul
rd /s /q "..\source\Models\obj" 2>nul

del /s /q "..\source\Processor\bin" 2>nul
rd /s /q "..\source\Processor\bin" 2>nul

del /s /q "..\source\Processor\obj" 2>nul
rd /s /q "..\source\Processor\obj" 2>nul

del /s /q "..\source\iisDefaultSite\bin" 2>nul
rd /s /q "..\source\iisDefaultSite\bin" 2>nul

del /s /q "..\source\iisDefaultSite\obj" 2>nul
rd /s /q "..\source\iisDefaultSite\obj" 2>nul

del /q "..\WebDeploymentPackage\*.*" 2>nul

rem ==============================================================
rem
rem package ui resource zips (wwwFiles, cdnFiles, privateFiles, layoutFiles, helpFiles)
rem Each subfolder under ui\ is zipped into source\Processor\ so the
rem collection installer can process them via Resource nodes in aoBase51.xml.
rem

set uiRoot=%repoRoot%\ui
set processorDir=%repoRoot%\source\Processor

for %%F in (wwwFiles cdnFiles privateFiles layoutFiles) do (
   del "%processorDir%\%%F.zip" 2>nul
   pushd "%uiRoot%\%%F"
   if errorlevel 1 (
      set "failStep=entering ui folder %%F"
      goto buildFailed
   )
   "c:\program files\7-zip\7z.exe" a -tzip -r "%processorDir%\%%F.zip" *
   if errorlevel 1 (
      set "failStep=zipping ui folder %%F"
      goto buildFailed
   )
   popd
)

del "%processorDir%\helpFiles.zip" 2>nul
pushd "%repoRoot%\helpfiles"
if errorlevel 1 (
   set "failStep=entering helpfiles folder"
   goto buildFailed
)
"c:\program files\7-zip\7z.exe" a -tzip -r "%processorDir%\helpFiles.zip" *
if errorlevel 1 (
   set "failStep=zipping helpfiles"
   goto buildFailed
)
popd

cd /d "%repoRoot%\scripts"

rem ==============================================================
rem
rem copy baseassets into WebApi webroot for static file serving
rem

robocopy "%repoRoot%\ui\wwwFiles\BaseAssets" "%repoRoot%\source\WebApi\webroot\baseassets" /MIR /NJH /NJS /NDL /NP
if errorlevel 8 (
   echo.
   echo FAILURE copying baseassets to WebApi webroot
   if %PAUSE_ON_ERROR%==1 pause
   exit /b %errorlevel%
)

rem ==============================================================
rem
rem build and pack NuGet packages (CPBase + Models + Processor)
rem CPBase and Models target netstandard2.0 for framework + core compatibility
rem Processor targets net48 (for framework NuGet consumers) and net10.0 (for core)
rem

set NuGetLocalPackagesFolder=C:\NuGetLocalPackages\

@echo.
@echo Building and packing NuGet packages...
@echo.

cd ..\source

dotnet build CPBase/CPBase.csproj --no-incremental --no-dependencies /property:AssemblyVersion=4.1.2.0 /property:FileVersion=%numericVersion% /property:Version=%versionNumber% -p:TargetFramework=netstandard2.0
if errorlevel 1 (
   echo.
   echo FAILURE building CPBase
   if %PAUSE_ON_ERROR%==1 pause
   exit /b %errorlevel%
)

dotnet build Models/Models.csproj --no-incremental --no-dependencies /property:AssemblyVersion=20.0.0.0 /property:FileVersion=%numericVersion% /property:Version=%versionNumber% -p:TargetFramework=netstandard2.0
if errorlevel 1 (
   echo.
   echo FAILURE building Models
   if %PAUSE_ON_ERROR%==1 pause
   exit /b %errorlevel%
)

dotnet build Processor/Processor.csproj --no-incremental --no-dependencies /property:Version=%versionNumber% /property:FileVersion=%numericVersion% -p:TargetFramework=net48
if errorlevel 1 (
   echo.
   echo FAILURE building Processor net48
   if %PAUSE_ON_ERROR%==1 pause
   exit /b %errorlevel%
)

dotnet build IisUtil/IisUtil.csproj --no-incremental --no-dependencies /property:Version=%versionNumber%
if errorlevel 1 (
   echo.
   echo FAILURE building IisUtil
   if %PAUSE_ON_ERROR%==1 pause
   exit /b %errorlevel%
)

dotnet build Processor/Processor.csproj --no-incremental --no-dependencies /property:Version=%versionNumber% /property:FileVersion=%numericVersion% -p:TargetFramework=net10.0
if errorlevel 1 (
   echo.
   echo FAILURE building Processor net10.0
   if %PAUSE_ON_ERROR%==1 pause
   exit /b %errorlevel%
)

dotnet pack CPBase/CPBase.csproj --configuration Debug --no-build --no-restore /property:PackageVersion=%versionNumber% -p:TargetFrameworks=netstandard2.0
if errorlevel 1 (
   echo.
   echo FAILURE packing CPBase
   if %PAUSE_ON_ERROR%==1 pause
   exit /b %errorlevel%
)

dotnet pack Models/Models.csproj --configuration Debug --no-build --no-restore /property:PackageVersion=%versionNumber% -p:TargetFrameworks=netstandard2.0
if errorlevel 1 (
   echo.
   echo FAILURE packing Models
   if %PAUSE_ON_ERROR%==1 pause
   exit /b %errorlevel%
)

dotnet pack Processor/Processor.csproj --configuration Debug --no-build --no-restore /property:PackageVersion=%versionNumber% -p:TargetFrameworks=net48
if errorlevel 1 (
   echo.
   echo FAILURE packing Processor
   if %PAUSE_ON_ERROR%==1 pause
   exit /b %errorlevel%
)

rem move packages to the NuGet work folder (outside the version folder), the local package cache,
rem and the temp staging folder used by the iisDefaultSite build
md "%NuGetPackFolder%" 2>nul
md "%NuGetStagingFolder%" 2>nul
if not exist "%NuGetPackFolder%" (
   set "failStep=creating the NuGet work folder %NuGetPackFolder%"
   goto buildFailed
)
if not exist "%NuGetStagingFolder%" (
   set "failStep=creating the NuGet staging folder %NuGetStagingFolder%"
   goto buildFailed
)
if not exist "%NuGetLocalPackagesFolder%" md "%NuGetLocalPackagesFolder%" 2>nul

move /y "CPBase\bin\debug\Contensive.CPBaseClass.%versionNumber%.nupkg" "%NuGetPackFolder%\"
if errorlevel 1 (
   set "failStep=moving Contensive.CPBaseClass nupkg"
   goto buildFailed
)
xcopy "%NuGetPackFolder%\Contensive.CPBaseClass.%versionNumber%.nupkg" "%NuGetLocalPackagesFolder%" /Y
if errorlevel 1 (
   set "failStep=copying Contensive.CPBaseClass nupkg to the local package folder"
   goto buildFailed
)
xcopy "%NuGetPackFolder%\Contensive.CPBaseClass.%versionNumber%.nupkg" "%NuGetStagingFolder%\" /Y
if errorlevel 1 (
   set "failStep=copying Contensive.CPBaseClass nupkg to the staging folder"
   goto buildFailed
)

move /y "Models\Bin\Debug\Contensive.DBModels.%versionNumber%.nupkg" "%NuGetPackFolder%\"
if errorlevel 1 (
   set "failStep=moving Contensive.DBModels nupkg"
   goto buildFailed
)
xcopy "%NuGetPackFolder%\Contensive.DBModels.%versionNumber%.nupkg" "%NuGetLocalPackagesFolder%" /Y
if errorlevel 1 (
   set "failStep=copying Contensive.DBModels nupkg to the local package folder"
   goto buildFailed
)
xcopy "%NuGetPackFolder%\Contensive.DBModels.%versionNumber%.nupkg" "%NuGetStagingFolder%\" /Y
if errorlevel 1 (
   set "failStep=copying Contensive.DBModels nupkg to the staging folder"
   goto buildFailed
)

move /y "Processor\bin\debug\Contensive.Processor.%versionNumber%.nupkg" "%NuGetPackFolder%\"
if errorlevel 1 (
   set "failStep=moving Contensive.Processor nupkg"
   goto buildFailed
)
xcopy "%NuGetPackFolder%\Contensive.Processor.%versionNumber%.nupkg" "%NuGetLocalPackagesFolder%" /Y
if errorlevel 1 (
   set "failStep=copying Contensive.Processor nupkg to the local package folder"
   goto buildFailed
)
xcopy "%NuGetPackFolder%\Contensive.Processor.%versionNumber%.nupkg" "%NuGetStagingFolder%\" /Y
if errorlevel 1 (
   set "failStep=copying Contensive.Processor nupkg to the staging folder"
   goto buildFailed
)

rem ==============================================================
rem
rem push the packages to the dev NuGet folder feed, GitHub repo contensive/nuget-dev,
rem so cloud sessions can build add-ons against unreleased core builds.
rem Runs only after all three packages built and packed (every failure above exits).
rem Never fails the build: problems are reported as warnings.
rem Requires a clone at NuGetDevRepoFolder signed in to GitHub. Skip with: set SKIP_NUGET_DEV=1
rem Skipped on main and master: release builds are not dev builds.
rem

set NuGetDevRepoFolder=C:\Git\nuget-dev
if "%SKIP_NUGET_DEV%"=="1" goto nugetDevDone
if not exist "%NuGetDevRepoFolder%\.git" goto nugetDevMissing

set nugetDevBranch=
for /f "delims=" %%b in ('git rev-parse --abbrev-ref HEAD') do set nugetDevBranch=%%b
if /i "%nugetDevBranch%"=="main" goto nugetDevReleaseBranch
if /i "%nugetDevBranch%"=="master" goto nugetDevReleaseBranch

git -C "%NuGetDevRepoFolder%" pull --rebase --quiet
if errorlevel 1 goto nugetDevFailed

if not exist "%NuGetDevRepoFolder%\packages" md "%NuGetDevRepoFolder%\packages"
xcopy "%NuGetPackFolder%\*.nupkg" "%NuGetDevRepoFolder%\packages\" /Y
if errorlevel 1 goto nugetDevFailed

git -C "%NuGetDevRepoFolder%" add packages
git -C "%NuGetDevRepoFolder%" commit --quiet -m "Core dev build %versionNumber% from branch %nugetDevBranch%"
if errorlevel 1 goto nugetDevFailed

git -C "%NuGetDevRepoFolder%" push --quiet
if errorlevel 1 goto nugetDevFailed

@echo Dev NuGet packages %versionNumber% pushed to contensive/nuget-dev
goto nugetDevDone

:nugetDevReleaseBranch
@echo Dev NuGet push skipped: branch %nugetDevBranch% is a release branch.
goto nugetDevDone

:nugetDevMissing
@echo WARNING: %NuGetDevRepoFolder% is not a git clone, so the dev NuGet push was skipped. Clone https://github.com/contensive/nuget-dev.git there to enable it.
goto nugetDevDone

:nugetDevFailed
@echo WARNING: the dev NuGet push to contensive/nuget-dev failed. The build continues. Packages are still in %NuGetPackFolder% and %NuGetLocalPackagesFolder%
if %PAUSE_ON_ERROR%==1 pause

:nugetDevDone

cd ..\scripts

rem ==============================================================
rem
rem build iisDefaultSite (framework ASPX) deployment package
rem This section can be removed when framework support is phased out.
rem Requires Visual Studio 2022 MSBuild for WebApplication targets.
rem

set msbuildLocation=C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\

@echo.
@echo Updating iisDefaultSite NuGet packages...
@echo.

cd ..\source\iisdefaultsite
dotnet remove package Contensive.CPBaseClass
dotnet add package Contensive.CPBaseClass --version "%versionNumber%" --source "%NuGetStagingFolder%"
if errorlevel 1 (
   set "failStep=adding package Contensive.CPBaseClass to iisDefaultSite"
   goto buildFailed
)

dotnet remove package Contensive.DbModels
dotnet add package Contensive.DbModels --version "%versionNumber%" --source "%NuGetStagingFolder%"
if errorlevel 1 (
   set "failStep=adding package Contensive.DbModels to iisDefaultSite"
   goto buildFailed
)

dotnet remove package Contensive.Processor
dotnet add package Contensive.Processor --version "%versionNumber%" --source "%NuGetStagingFolder%"
if errorlevel 1 (
   set "failStep=adding package Contensive.Processor to iisDefaultSite"
   goto buildFailed
)
cd ..\..\scripts

@echo.
@echo Building iisDefaultSite (framework ASPX)...
@echo.

del /q "..\WebDeploymentPackage\*.*" 2>nul

cd ..\source

dotnet restore ContensiveAspx.sln --source "%NuGetStagingFolder%" --source https://api.nuget.org/v3/index.json
if errorlevel 1 (
   set "failStep=restoring iisDefaultSite packages"
   goto buildFailed
)

rem --- Step 1: build-only (no packaging) to generate DefaultSite.dll.config
rem     with the correct auto-generated binding redirects
"%msbuildLocation%msbuild.exe" ContensiveAspx.sln
if errorlevel 1 (
   set "failStep=building iisDefaultSite (redirect generation pass)"
   goto buildFailed
)

rem --- Step 2: patch Web.config <runtime> with the auto-generated redirects
@echo.
@echo Syncing binding redirects from DefaultSite.dll.config into Web.config...
@echo.
powershell -NoProfile -Command ^
  "$dllCfg = [xml](Get-Content 'iisDefaultSite\bin\DefaultSite.dll.config');" ^
  "$webCfg = [xml](Get-Content 'iisDefaultSite\Web.config');" ^
  "$newRuntime = $webCfg.ImportNode($dllCfg.configuration.runtime, $true);" ^
  "$oldRuntime = $webCfg.configuration.runtime;" ^
  "[void]$webCfg.configuration.ReplaceChild($newRuntime, $oldRuntime);" ^
  "$utf8 = New-Object System.Text.UTF8Encoding($true);" ^
  "$writer = New-Object System.Xml.XmlTextWriter('iisDefaultSite\Web.config', $utf8);" ^
  "$writer.Formatting = 'Indented';" ^
  "$webCfg.Save($writer);" ^
  "$writer.Close();"
if errorlevel 1 (
   set "failStep=syncing binding redirects into Web.config"
   goto buildFailed
)

rem --- Step 3: rebuild with packaging — now Web.config has the correct redirects
del /q "..\WebDeploymentPackage\*.*" 2>nul
"%msbuildLocation%msbuild.exe" ContensiveAspx.sln /p:DeployOnBuild=true /p:PublishProfile=defaultSite
if errorlevel 1 (
   set "failStep=building iisDefaultSite (packaging pass)"
   goto buildFailed
)

rem the package updates above rewrite tracked files; put them back so the tree stays clean for the release runner
call :restoreTrackedBuildFiles

md "%deploymentFolderRoot%%versionNumber%\FrameworkSite" 2>nul
xcopy "..\WebDeploymentPackage\*.zip" "%deploymentFolderRoot%%versionNumber%\FrameworkSite\" /Y
if errorlevel 1 (
   set "failStep=copying the FrameworkSite package"
   goto buildFailed
)

cd ..\scripts

rem ==============================================================
rem
rem publish WebApi as a self-contained deployment to a folder
rem This produces a complete deployment folder with all dependencies
rem

@echo.
@echo Publishing WebApi...
@echo.

cd ..\source

dotnet publish WebApi/WebApi.csproj --configuration Release --output "%deploymentFolderRoot%%versionNumber%\WebApi" --runtime win-x64 --self-contained false /property:Version=%versionNumber% /property:FileVersion=%numericVersion%
if errorlevel 1 (
   echo.
   echo FAILURE publishing WebApi
   if %PAUSE_ON_ERROR%==1 pause
   exit /b %errorlevel%
)

cd ..\scripts

rem ==============================================================
rem
rem publish CLI for .NET 10.0
rem

@echo.
@echo Publishing CLI (net10.0)...
@echo.

cd ..\source

dotnet publish Cli/Cli.csproj --configuration Release --output "%deploymentFolderRoot%%versionNumber%\Cli" --runtime win-x64 --self-contained false /property:Version=%versionNumber% /property:FileVersion=%numericVersion% -p:TargetFramework=net10.0
if errorlevel 1 (
   echo.
   echo FAILURE publishing CLI
   if %PAUSE_ON_ERROR%==1 pause
   exit /b %errorlevel%
)

cd ..\scripts

rem ==============================================================
rem
rem publish IisUtil for .NET 10.0 (into Cli folder alongside cc.exe)
rem

@echo.
@echo Publishing IisUtil (net10.0-windows)...
@echo.

cd ..\source

dotnet publish IisUtil/IisUtil.csproj --configuration Release --output "%deploymentFolderRoot%%versionNumber%\Cli" --runtime win-x64 --self-contained false /property:Version=%versionNumber%
if errorlevel 1 (
   echo.
   echo FAILURE publishing IisUtil
   if %PAUSE_ON_ERROR%==1 pause
   exit /b %errorlevel%
)

cd ..\scripts

rem ==============================================================
rem
rem publish TaskService for .NET 10.0
rem

@echo.
@echo Publishing TaskService (net10.0)...
@echo.

cd ..\source

dotnet publish TaskService/TaskService.csproj --configuration Release --output "%deploymentFolderRoot%%versionNumber%\TaskService" --runtime win-x64 --self-contained false /property:Version=%versionNumber% /property:FileVersion=%numericVersion%
if errorlevel 1 (
   echo.
   echo FAILURE publishing TaskService
   if %PAUSE_ON_ERROR%==1 pause
   exit /b %errorlevel%
)

rem -- copy iisutil into TaskService folder (needed for syncIpBlocksToIIS)
copy "%deploymentFolderRoot%%versionNumber%\Cli\iisutil.exe" "%deploymentFolderRoot%%versionNumber%\TaskService\iisutil.exe"
if errorlevel 1 (
   set "failStep=copying iisutil.exe into TaskService"
   goto buildFailed
)
copy "%deploymentFolderRoot%%versionNumber%\Cli\iisutil.dll" "%deploymentFolderRoot%%versionNumber%\TaskService\iisutil.dll" 2>nul
copy "%deploymentFolderRoot%%versionNumber%\Cli\iisutil.runtimeconfig.json" "%deploymentFolderRoot%%versionNumber%\TaskService\iisutil.runtimeconfig.json" 2>nul
copy "%deploymentFolderRoot%%versionNumber%\Cli\iisutil.deps.json" "%deploymentFolderRoot%%versionNumber%\TaskService\iisutil.deps.json" 2>nul

cd ..\scripts

rem ==============================================================
rem
rem create a web.config for IIS reverse proxy hosting
rem This tells IIS to hand off requests to the Kestrel process
rem

@echo.
@echo Creating IIS web.config for reverse proxy...
@echo.

(
echo ^<?xml version="1.0" encoding="utf-8"?^>
echo ^<configuration^>
echo   ^<system.webServer^>
echo     ^<handlers^>
echo       ^<remove name="aspNetCore" /^>
echo       ^<add name="aspNetCore" path="*" verb="*" modules="AspNetCoreModuleV2" resourceType="Unspecified" /^>
echo     ^</handlers^>
echo     ^<aspNetCore processPath="dotnet"
echo                  arguments=".\WebApi.dll"
echo                  stdoutLogEnabled="true"
echo                  stdoutLogFile=".\logs\stdout"
echo                  hostingModel="InProcess"^>
echo       ^<environmentVariables^>
echo         ^<environmentVariable name="ASPNETCORE_ENVIRONMENT" value="Production" /^>
echo       ^</environmentVariables^>
echo     ^</aspNetCore^>
echo     ^<security^>
echo       ^<requestFiltering^>
echo         ^<requestLimits maxAllowedContentLength="1073741824" /^>
echo       ^</requestFiltering^>
echo     ^</security^>
echo   ^</system.webServer^>
echo ^</configuration^>
) > "%deploymentFolderRoot%%versionNumber%\WebApi\web.config"

rem ==============================================================
rem
rem create the logs folder for stdout logging
rem

md "%deploymentFolderRoot%%versionNumber%\WebApi\logs" 2>nul

rem ==============================================================
rem
rem copy install/uninstall scripts into the deployment folder
rem

copy "%repoRoot%\etc\install-core.ps1" "%deploymentFolderRoot%%versionNumber%\install.ps1"
if errorlevel 1 (
   set "failStep=copying etc\install-core.ps1"
   goto buildFailed
)
copy "%repoRoot%\etc\uninstall-core.ps1" "%deploymentFolderRoot%%versionNumber%\uninstall.ps1"
if errorlevel 1 (
   set "failStep=copying etc\uninstall-core.ps1"
   goto buildFailed
)
copy "%repoRoot%\etc\upgrade-core.ps1" "%deploymentFolderRoot%%versionNumber%\upgrade.ps1"
if errorlevel 1 (
   set "failStep=copying etc\upgrade-core.ps1"
   goto buildFailed
)
copy "%repoRoot%\etc\install-core.cmd" "%deploymentFolderRoot%%versionNumber%\install.cmd"
if errorlevel 1 (
   set "failStep=copying etc\install-core.cmd"
   goto buildFailed
)
copy "%repoRoot%\etc\uninstall-core.cmd" "%deploymentFolderRoot%%versionNumber%\uninstall.cmd"
if errorlevel 1 (
   set "failStep=copying etc\uninstall-core.cmd"
   goto buildFailed
)
copy "%repoRoot%\etc\upgrade-core.cmd" "%deploymentFolderRoot%%versionNumber%\upgrade.cmd"
if errorlevel 1 (
   set "failStep=copying etc\upgrade-core.cmd"
   goto buildFailed
)
copy "%repoRoot%\etc\upgrade-full-core.ps1" "%deploymentFolderRoot%%versionNumber%\upgrade-full.ps1"
if errorlevel 1 (
   set "failStep=copying etc\upgrade-full-core.ps1"
   goto buildFailed
)
copy "%repoRoot%\etc\upgrade-full-core.cmd" "%deploymentFolderRoot%%versionNumber%\upgrade-full.cmd"
if errorlevel 1 (
   set "failStep=copying etc\upgrade-full-core.cmd"
   goto buildFailed
)
copy "%repoRoot%\etc\README-core.txt" "%deploymentFolderRoot%%versionNumber%\README.txt"
if errorlevel 1 (
   set "failStep=copying etc\README-core.txt"
   goto buildFailed
)

rem ==============================================================
rem
rem copy install-scripts into the deployment scripts folder
rem

md "%deploymentFolderRoot%%versionNumber%\scripts" 2>nul
copy "%repoRoot%\etc\install-scripts\*" "%deploymentFolderRoot%%versionNumber%\scripts\"
if errorlevel 1 (
   set "failStep=copying etc\install-scripts\*"
   goto buildFailed
)

rem ==============================================================
rem
rem copy Docker setup documentation into the deployment folder
rem

md "%deploymentFolderRoot%%versionNumber%\Docker" 2>nul
copy "%repoRoot%\etc\Docker\*" "%deploymentFolderRoot%%versionNumber%\Docker\"
if errorlevel 1 (
   set "failStep=copying etc\Docker\*"
   goto buildFailed
)

rem ==============================================================
rem
rem create a single zip distribution package
rem

@echo.
@echo Creating distribution package...
@echo.

rem 7z a updates an existing archive, so make sure none is there
del /q "%deploymentFolderRoot%%versionNumber%\contensive.zip" 2>nul

"c:\program files\7-zip\7z.exe" a "%deploymentFolderRoot%%versionNumber%\contensive.zip" "%deploymentFolderRoot%%versionNumber%\*"
if errorlevel 1 (
   echo.
   echo FAILURE creating zip package
   if %PAUSE_ON_ERROR%==1 pause
   exit /b 1
)

if not exist "%deploymentFolderRoot%%versionNumber%\contensive.zip" (
   set "failStep=contensive.zip was not created"
   goto buildFailed
)
set zipSize=
for %%Z in ("%deploymentFolderRoot%%versionNumber%\contensive.zip") do set zipSize=%%~zZ
if "%zipSize%"=="" set zipSize=0
if "%zipSize%"=="0" (
   set "failStep=contensive.zip is empty"
   goto buildFailed
)

rem ==============================================================
rem
rem remove source files, leaving only contensive.zip in the version folder
rem

@echo.
@echo Cleaning up build artifacts...
@echo.

rd /s /q "%deploymentFolderRoot%%versionNumber%\WebApi" 2>nul
rd /s /q "%deploymentFolderRoot%%versionNumber%\Cli" 2>nul
rd /s /q "%deploymentFolderRoot%%versionNumber%\TaskService" 2>nul
rd /s /q "%deploymentFolderRoot%%versionNumber%\scripts" 2>nul
del /q "%deploymentFolderRoot%%versionNumber%\install.ps1" 2>nul
del /q "%deploymentFolderRoot%%versionNumber%\uninstall.ps1" 2>nul
del /q "%deploymentFolderRoot%%versionNumber%\upgrade.ps1" 2>nul
del /q "%deploymentFolderRoot%%versionNumber%\install.cmd" 2>nul
del /q "%deploymentFolderRoot%%versionNumber%\uninstall.cmd" 2>nul
del /q "%deploymentFolderRoot%%versionNumber%\upgrade.cmd" 2>nul
del /q "%deploymentFolderRoot%%versionNumber%\upgrade-full.ps1" 2>nul
del /q "%deploymentFolderRoot%%versionNumber%\upgrade-full.cmd" 2>nul
del /q "%deploymentFolderRoot%%versionNumber%\README.txt" 2>nul
rd /s /q "%deploymentFolderRoot%%versionNumber%\FrameworkSite" 2>nul
rd /s /q "%deploymentFolderRoot%%versionNumber%\Docker" 2>nul

rem NuGet work folders were never in the version folder; remove them (the parent only if empty)
rd /s /q "%nugetWorkFolder%" 2>nul
rd "%deploymentFolderRoot%_nuget" 2>nul

rem ==============================================================
rem
rem done
rem

@echo.
@echo ==============================================================
@echo Build complete: %versionNumber%
@echo.
@echo Deployment folder:
@echo   %deploymentFolderRoot%%versionNumber%\
@echo.
@echo Distribution package:
@echo   %deploymentFolderRoot%%versionNumber%\contensive.zip
@echo.
@echo To install on a server:
@echo   1. Copy the zip to the server and extract
@echo   2. Run install.cmd as Administrator (or see README.txt)
@echo   3. Create core WebApi apps:      cc -n appName domainName
@echo   4. Create framework ASPX apps:   cc -nf appName domainName
@echo ==============================================================
@echo.

rem the Processor build refreshes bot data files and the iisDefaultSite step edits its csproj;
rem put the committed copies back so the tree stays clean for the release runner (the zip keeps the fresh data)
call :restoreTrackedBuildFiles

if %PAUSE_ON_ERROR%==1 pause
exit /b 0

rem ==============================================================
rem
rem common failure exit: set failStep, then goto buildFailed
rem
:buildFailed
call :restoreTrackedBuildFiles
echo.
echo FAILURE %failStep%
if %PAUSE_ON_ERROR%==1 pause
exit /b 1

rem undo build-time edits to tracked files:
rem  - dotnet add package rewrites iisDefaultSite.csproj with the build's version
rem  - binding-redirect sync rewrites iisDefaultSite Web.config with auto-generated redirects
rem  - Processor.csproj (UpdateBotDetectionData) downloads fresh regexes.yaml and crawler-user-agents.json
:restoreTrackedBuildFiles
git -C "%repoRoot%" checkout -- source/iisDefaultSite/iisDefaultSite.csproj source/iisDefaultSite/Web.config source/Processor/regexes.yaml source/Processor/crawler-user-agents.json
exit /b 0
