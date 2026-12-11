param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [string]$ExePath = '',
    [switch]$SkipDownload
)

$ErrorActionPreference = 'Stop'

# Shared Win32/UIA/screenshot helpers.
. (Join-Path $PSScriptRoot 'verify-common.ps1')
$base = Split-Path -Parent $PSScriptRoot
$exe = if ($ExePath) { $ExePath } else { "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe" }
$sample = "$base\samples\sample.pdf"
$offlineRoot = Join-Path $env:LOCALAPPDATA 'PdfDesk\models\translate'

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500

if (-not $SkipDownload -and -not (Test-Path (Join-Path $offlineRoot 'en-zh\encoder_model_quantized.onnx'))) {
    Write-Output 'downloading offline packs (about 345 MB)...'
    Push-Location $base
    dotnet run --project tools/PdfDesk.Bench -- --download-offline $offlineRoot | Out-Host
    Pop-Location
}

if (-not (Test-Path (Join-Path $offlineRoot 'en-zh\encoder_model_quantized.onnx'))) {
    throw 'offline packs are not installed'
}

$settingsPath = Join-Path $env:LOCALAPPDATA 'PdfDesk\settings.json'
$settingsBackup = Join-Path $env:TEMP 'pdfdesk-settings-offline-backup.json'
# Recover from a previous crashed run before taking a new backup.
if (Test-Path $settingsBackup) {
    if (Test-Path $settingsPath) { Copy-Item $settingsBackup $settingsPath -Force }
    Remove-Item $settingsBackup -Force
}
if (Test-Path $settingsPath) { Copy-Item $settingsPath $settingsBackup -Force }

$settings = @{}
if (Test-Path $settingsBackup) {
    try {
        $existing = Get-Content $settingsBackup -Raw | ConvertFrom-Json -AsHashtable
        if ($existing) { $settings = $existing }
    } catch {
        $settings = @{}
    }
}
$settings['PreferOfflineTranslation'] = $true
$settings['TranslateConsentGiven'] = $false
$settings['TranslateBaseUrl'] = ''
$settings['TranslateTargetLanguage'] = '简体中文'
$settings | ConvertTo-Json -Depth 6 | Set-Content -Path $settingsPath -Encoding UTF8

$startup = Join-Path $env:LOCALAPPDATA 'PdfDesk\startup.log'
Remove-Item $startup -Force -ErrorAction SilentlyContinue

$p = $null
try {

$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$handle = [IntPtr]$p.MainWindowHandle
if ($handle -eq [IntPtr]::Zero) { throw 'main window not ready' }
Force-Foreground $handle
Start-Sleep -Seconds 3

function Find-Element([string]$automationId) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

$button = Find-Element 'TranslateButton'
if ($null -eq $button) { throw 'TranslateButton not found' }
$button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

$text = ''
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Seconds 1
    $element = Find-Element 'TranslationText'
    if ($null -ne $element) { $text = $element.Current.Name }
    if ($text -match '[\u4e00-\u9fff]') { break }
}

$preview = if ($text.Length -gt 120) { $text.Substring(0, 120) } else { $text }
Write-Output "offline translation length=$($text.Length)"
Write-Output "offline translation preview=[$preview]"

if ($text -notmatch '[\u4e00-\u9fff]') { throw "offline translation produced no Chinese text: [$text]" }

Write-Output 'offline verify finished'

}
finally {
    if ($null -ne $p -and -not $p.HasExited) {
        $p.CloseMainWindow() | Out-Null
        Start-Sleep -Seconds 2
    }
    foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
    if (Test-Path $settingsBackup) {
        Copy-Item $settingsBackup $settingsPath -Force
        Remove-Item $settingsBackup -Force
    }
}
