param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [switch]$SkipTests,
    [switch]$SkipSmoke,
    [switch]$Force,
    [switch]$OpenFolder
)

# One-click packaging for PdfDesk:
#   build -> unit/integration tests -> publish (tools/publish.ps1) -> versioned zip + sha256 -> smoke test.
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File tools\package.ps1
#   powershell -ExecutionPolicy Bypass -File tools\package.ps1 -SkipTests
#   powershell -ExecutionPolicy Bypass -File tools\package.ps1 -Configuration Debug -OpenFolder
#
# ASCII only on purpose: Windows PowerShell 5.1 parses .ps1 as ANSI, so Chinese literals
# would be garbled (and can even corrupt file names). User-facing text lives in
# tools/package-readme.txt instead.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$base = Split-Path -Parent $PSScriptRoot
$appProject = Join-Path $base 'src\PdfDesk.App\PdfDesk.App.csproj'
$coreTests = Join-Path $base 'tests\PdfDesk.Core.Tests\PdfDesk.Core.Tests.csproj'
$integrationTests = Join-Path $base 'tests\PdfDesk.Integration.Tests\PdfDesk.Integration.Tests.csproj'
$publishScript = Join-Path $base 'tools\publish.ps1'
$smokeScript = Join-Path $base 'tools\smoke.ps1'
$distRoot = Join-Path $base 'dist'
$distFolder = Join-Path $distRoot "PdfDesk-win-x64\$Configuration"
$distExe = Join-Path $distFolder 'PdfDesk.exe'
$rawZip = Join-Path $distRoot "PdfDesk-win-x64-$Configuration.zip"
$total = [System.Diagnostics.Stopwatch]::StartNew()

function Write-Step([string]$text) {
    Write-Output ''
    Write-Output ("==> " + $text)
}

function Assert-ExitCode([string]$what) {
    if ($LASTEXITCODE -ne 0) {
        throw "$what failed with exit code $LASTEXITCODE"
    }
}

# --- preflight -------------------------------------------------------------------------
Write-Step "Preflight"
if (-not (Test-Path $appProject)) { throw "project not found: $appProject" }
if (-not (Test-Path $publishScript)) { throw "publish script not found: $publishScript" }
if ($null -eq (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "dotnet SDK not found in PATH" }

$version = '0.0.0'
$versionMatch = Select-String -Path $appProject -Pattern '<Version>([^<]+)</Version>' | Select-Object -First 1
if ($null -ne $versionMatch) { $version = $versionMatch.Matches[0].Groups[1].Value.Trim() }
Write-Output "version   : $version"
Write-Output "config    : $Configuration"

# A PdfDesk started from the dist folder would lock files and break the publish step.
$running = @(Get-Process PdfDesk -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    if (-not $Force) {
        throw "PdfDesk is running ($($running.Count) process). Close it first, or pass -Force to kill it."
    }

    Write-Output "killing $($running.Count) PdfDesk process(es) (-Force)"
    $running | ForEach-Object { $_.Kill() }
    Start-Sleep -Milliseconds 800
}

# --- build -----------------------------------------------------------------------------
Write-Step "Build ($Configuration)"
& dotnet build $appProject -c $Configuration -v q --nologo
Assert-ExitCode 'build'

# --- tests -----------------------------------------------------------------------------
if ($SkipTests) {
    Write-Step "Tests skipped (-SkipTests)"
} else {
    Write-Step "Unit tests"
    & dotnet test $coreTests -c $Configuration --nologo -v q
    Assert-ExitCode 'unit tests'

    Write-Step "Integration tests"
    & dotnet test $integrationTests -c $Configuration --nologo -v q
    Assert-ExitCode 'integration tests'
}

# --- publish ---------------------------------------------------------------------------
Write-Step "Publish"
if (-not (Test-Path $distRoot)) { New-Item -ItemType Directory -Path $distRoot | Out-Null }
$publishLog = Join-Path $distRoot 'publish.log'
# Compress-Archive writes a progress bar that floods the console; capture it and only
# surface the two summary lines (or the tail of the log when something fails).
& powershell -NoProfile -ExecutionPolicy Bypass -File $publishScript -Configuration $Configuration *> $publishLog
$publishExit = $LASTEXITCODE
if (Test-Path $publishLog) {
    Get-Content $publishLog | Where-Object { $_ -match '^published: |^zip: ' } |
        ForEach-Object { Write-Output ("    " + $_.Trim()) }
}

if ($publishExit -ne 0 -or -not (Test-Path $distExe)) {
    if (Test-Path $publishLog) {
        Write-Output '    --- last lines of publish.log ---'
        Get-Content $publishLog -Tail 15 | ForEach-Object { Write-Output ("    " + $_) }
    }

    throw "publish failed (exit code $publishExit)"
}

Remove-Item $publishLog -Force -ErrorAction SilentlyContinue

# Versioned artifact name: PdfDesk-<version>-win-x64.zip
$zipName = "PdfDesk-$version-win-x64.zip"
$zipPath = Join-Path $distRoot $zipName
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Move-Item $rawZip $zipPath -Force

$hash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash
$hashPath = "$zipPath.sha256"
"$hash  $zipName" | Set-Content -Path $hashPath -Encoding ASCII

# --- smoke test on the published exe ---------------------------------------------------
$smokePassed = $false
if ($SkipSmoke) {
    Write-Step "Smoke test skipped (-SkipSmoke)"
} else {
    Write-Step "Smoke test (published exe)"
    $smokeOutput = & powershell -NoProfile -ExecutionPolicy Bypass -File $smokeScript -ExePath $distExe -Configuration $Configuration 2>&1
    $smokeText = ($smokeOutput | Out-String)
    $smokePassed = ($smokeText -match 'alive=True') -and ($smokeText -match 'no crash\.log')
    ($smokeText -split "`r?`n" | Where-Object { $_ -match 'alive=|MainWindowTitle|PrivateMB|no crash|crash\.log' }) |
        ForEach-Object { Write-Output ("    " + $_.Trim()) }
    if (-not $smokePassed) { throw "smoke test failed on the published exe (see output above)" }
}

# --- summary ---------------------------------------------------------------------------
$files = @(Get-ChildItem $distFolder -Recurse -File)
$folderMb = [int](($files | Measure-Object Length -Sum).Sum / 1MB)
$zipMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
$total.Stop()

Write-Step "Done"
Write-Output "version   : $version ($Configuration)"
Write-Output "folder    : $distFolder"
Write-Output "files     : $($files.Count), $folderMb MB"
Write-Output "zip       : $zipPath"
Write-Output "zip size  : $zipMb MB"
Write-Output "sha256    : $hash"
Write-Output "checksum  : $hashPath"
Write-Output "smoke     : $(if ($SkipSmoke) { 'skipped' } elseif ($smokePassed) { 'passed' } else { 'failed' })"
Write-Output "elapsed   : $([int]$total.Elapsed.TotalSeconds) s"

if ($OpenFolder) {
    Start-Process explorer.exe $distRoot
}
