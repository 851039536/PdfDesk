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
$scan = Join-Path $env:TEMP 'pdfdesk-scan.pdf'

if (-not (Test-Path $scan)) {
    Push-Location $base
    dotnet run --project tools/PdfDesk.Bench -- --make-scan $scan | Out-Host
    Pop-Location
}

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500
Remove-Item (Join-Path $env:LOCALAPPDATA 'PdfDesk\ocr') -Recurse -Force -ErrorAction SilentlyContinue
$startup = Join-Path $env:LOCALAPPDATA 'PdfDesk\startup.log'
Remove-Item $startup -Force -ErrorAction SilentlyContinue

function Start-App {
    $p = Start-Process -FilePath $exe -ArgumentList $scan -PassThru
    for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
        Start-Sleep -Milliseconds 500
        $p.Refresh()
    }
    if ($p.MainWindowHandle -eq [IntPtr]::Zero) { throw 'main window not ready' }
    Force-Foreground ([IntPtr]$p.MainWindowHandle)
    Start-Sleep -Seconds 3
    return $p
}

function Find-Element([string]$automationId) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($script:handle)
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Invoke-Element([string]$automationId) {
    $element = Find-Element $automationId
    if ($null -eq $element) { return $false }
    $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    return $true
}

function Read-ElementName([string]$automationId) {
    $element = Find-Element $automationId
    if ($null -eq $element) { return '' }
    return $element.Current.Name
}

function Search-For([string]$query) {
    Invoke-Element 'FindButton' | Out-Null
    Start-Sleep -Milliseconds 500
    $box = Find-Element 'SearchBox'
    if ($null -eq $box) { throw 'SearchBox not found' }
    $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($query)
    Start-Sleep -Milliseconds 300
    Invoke-Element 'SearchButton' | Out-Null
    Start-Sleep -Seconds 2
    return (Read-ElementName 'SearchStatus')
}

# ===== 第一次：识别全文 → 搜索 =====
$script:handle = [IntPtr]::Zero
$p = Start-App
$script:handle = [IntPtr]$p.MainWindowHandle

$started = Invoke-Element 'ScanRecognizeAllButton'
if (-not $started) { $started = Invoke-Element 'OcrAllButton' }
if (-not $started) { throw 'no OCR-all entry point found' }
Write-Output "ocr-all started via scan bar=$started"

$status = ''
for ($i = 0; $i -lt 30; $i++) {
    Start-Sleep -Seconds 1
    $status = Read-ElementName 'TranslationStatus'
    if ($status -match '识别完成') { break }
}
Write-Output "ocr status=[$status]"
if ($status -notmatch '识别完成') { throw "document OCR did not finish: [$status]" }

$searchStatus = Search-For 'PdfDesk'
Write-Output "search status (first run)=[$searchStatus]"
if ($searchStatus -match '无结果' -or $searchStatus -eq '') { throw "OCR search found nothing: [$searchStatus]" }

$list = Find-Element 'SearchResultList'
$items = 0
if ($null -ne $list) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $items = $list.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition).Count
}
Write-Output "result rows (first run)=$items"

$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }

# ===== 第二次：重启后不识别，直接搜索（验证落盘缓存）=====
$p = Start-App
$script:handle = [IntPtr]$p.MainWindowHandle
$searchStatus = Search-For 'PdfDesk'
Write-Output "search status (restart)=[$searchStatus]"
if ($searchStatus -match '无结果' -or $searchStatus -eq '') { throw "OCR cache did not survive restart: [$searchStatus]" }

$list = Find-Element 'SearchResultList'
$items = 0
if ($null -ne $list) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $items = $list.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition).Count
}
Write-Output "result rows (restart)=$items"
if ($items -lt 1) { throw 'restart search returned no rows' }

$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }

if (Test-Path $startup) {
    Get-Content $startup -Tail 30 | Where-Object { $_ -match 'ocr|Ocr' } | ForEach-Object { Write-Output "log: $_" }
}

Write-Output 'scan search verify finished'
