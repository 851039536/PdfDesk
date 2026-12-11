param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [string]$ExePath = ''
)

$ErrorActionPreference = 'Stop'

# Shared Win32/UIA/screenshot helpers.
. (Join-Path $PSScriptRoot 'verify-common.ps1')
$base = Split-Path -Parent $PSScriptRoot
$exe = if ($ExePath) { $ExePath } else { "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe" }
$sample = "$base\samples\sample.pdf"

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500

$cache = Join-Path $env:LOCALAPPDATA 'PdfDesk\ocr'
Remove-Item $cache -Recurse -Force -ErrorAction SilentlyContinue
$startup = Join-Path $env:LOCALAPPDATA 'PdfDesk\startup.log'
Remove-Item $startup -Force -ErrorAction SilentlyContinue

$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$handle = [IntPtr]$p.MainWindowHandle
if ($handle -eq [IntPtr]::Zero) { throw 'main window not ready' }
Force-Foreground $handle
Start-Sleep -Seconds 3

function Invoke-Button([string]$automationId) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
    $button = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -eq $button) { throw "$automationId not found" }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Read-ElementName([string]$automationId) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
    $element = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -eq $element) { return '' }
    return $element.Current.Name
}

Invoke-Button 'OcrButton'
Start-Sleep -Seconds 8

$text = Read-ElementName 'TranslationText'
$meta = Read-ElementName 'TranslationMeta'
$preview = if ($text.Length -gt 160) { $text.Substring(0, 160) } else { $text }
Write-Output "ocr text length=$($text.Length)"
Write-Output "ocr preview=[$preview]"
Write-Output "ocr meta=[$meta]"

if ($text.Length -lt 20) { throw "OCR produced too little text: [$text]" }

Invoke-Button 'OcrButton'
Start-Sleep -Seconds 3

$log = if (Test-Path $startup) { Get-Content $startup -Raw } else { '' }
$cacheHit = $log -match 'ocr page 1 cached'
Write-Output "cache hit on second click=$cacheHit"
if (-not $cacheHit) { throw 'second OCR click did not hit the cache' }

$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }

Write-Output 'ocr verify finished'
