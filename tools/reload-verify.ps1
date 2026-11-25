param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

# 打开 2 页 PDF，磁盘上替换成 3 页版本，确认弹出「文件已变更」并能在点击后重新加载。
$ErrorActionPreference = 'Stop'
$base = 'E:\programDevelopment\desktop\PdfDesk'
$shotDir = Join-Path $env:TEMP 'PdfDesk-verify'
New-Item -ItemType Directory -Path $shotDir -Force | Out-Null
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$pdf = "$base\samples\reload-test.pdf"
$replacement = "$base\samples\reload-test-3p.pdf"

function New-Pdf([string]$path, [int]$pageCount) {
    $objs = New-Object System.Collections.Generic.List[string]
    $kids = @()
    for ($i = 0; $i -lt $pageCount; $i++) {
        $kids += "$(3 + $i * 2) 0 R"
    }

    $objs.Add('<< /Type /Catalog /Pages 2 0 R >>')
    $objs.Add("<< /Type /Pages /Kids [$($kids -join ' ')] /Count $pageCount >>")

    $fontNumber = 3 + $pageCount * 2
    for ($i = 0; $i -lt $pageCount; $i++) {
        $content = "BT /F1 24 Tf 72 700 Td (Reload page $($i + 1)) Tj ET"
        $objs.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 $fontNumber 0 R >> >> /Contents $(4 + $i * 2) 0 R >>")
        $objs.Add('<< /Length ' + [Text.Encoding]::ASCII.GetByteCount($content) + " >>`nstream`n" + $content + "`nendstream")
    }

    $objs.Add('<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>')

    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append("%PDF-1.4`n")
    $offsets = @()
    for ($i = 0; $i -lt $objs.Count; $i++) {
        $offsets += [Text.Encoding]::ASCII.GetByteCount($sb.ToString())
        [void]$sb.Append("$($i + 1) 0 obj`n$($objs[$i])`nendobj`n")
    }
    $xref = [Text.Encoding]::ASCII.GetByteCount($sb.ToString())
    [void]$sb.Append("xref`n0 $($objs.Count + 1)`n")
    [void]$sb.Append("0000000000 65535 f `n")
    foreach ($o in $offsets) { [void]$sb.Append(('{0:D10} 00000 n ' -f $o) + "`n") }
    [void]$sb.Append("trailer`n<< /Size $($objs.Count + 1) /Root 1 0 R >>`nstartxref`n$xref`n%%EOF`n")
    [IO.File]::WriteAllText($path, $sb.ToString(), [Text.Encoding]::ASCII)
}

New-Pdf $pdf 2
New-Pdf $replacement 3
Write-Output "prepared 2-page=$pdf 3-page=$replacement"

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type @"
using System;
using System.Runtime.InteropServices;
public class PdfDeskReloadUi {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr processId);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint attach, uint attachTo, bool join);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
}
"@

function Force-Foreground([IntPtr]$handle) {
    [PdfDeskReloadUi]::ShowWindow($handle, 9) | Out-Null
    $foreground = [PdfDeskReloadUi]::GetForegroundWindow()
    $currentThread = [PdfDeskReloadUi]::GetCurrentThreadId()
    $foregroundThread = [PdfDeskReloadUi]::GetWindowThreadProcessId($foreground, [IntPtr]::Zero)
    [PdfDeskReloadUi]::AttachThreadInput($currentThread, $foregroundThread, $true) | Out-Null
    [PdfDeskReloadUi]::BringWindowToTop($handle) | Out-Null
    [PdfDeskReloadUi]::SetForegroundWindow($handle) | Out-Null
    [PdfDeskReloadUi]::AttachThreadInput($currentThread, $foregroundThread, $false) | Out-Null
    Start-Sleep -Milliseconds 400
}

function Find-ById($parent, [string]$id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $parent.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Save-Shot([IntPtr]$handle, [string]$name) {
    $winRect = New-Object PdfDeskReloadUi+RECT
    [PdfDeskReloadUi]::GetWindowRect($handle, [ref]$winRect) | Out-Null
    $shot = New-Object System.Drawing.Bitmap(($winRect.Right - $winRect.Left), ($winRect.Bottom - $winRect.Top))
    $graphics = [System.Drawing.Graphics]::FromImage($shot)
    $hdc = $graphics.GetHdc()
    [PdfDeskReloadUi]::PrintWindow($handle, $hdc, 2) | Out-Null
    $graphics.ReleaseHdc($hdc)
    $graphics.Dispose()
    $target = Join-Path $shotDir $name
    $shot.Save($target, [System.Drawing.Imaging.ImageFormat]::Png)
    $shot.Dispose()
    Write-Output "screenshot=$target"
}

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500

$log = Join-Path $env:LOCALAPPDATA 'PdfDesk\startup.log'
$crash = Join-Path $env:LOCALAPPDATA 'PdfDesk\crash.log'
$state = Join-Path $env:LOCALAPPDATA 'PdfDesk\state.json'
foreach ($f in @($log, $crash)) { if (Test-Path $f) { Remove-Item $f -Force } }
Remove-Item $state -Force -ErrorAction SilentlyContinue

$env:PDFDESK_DIAG = '1'
$p = Start-Process -FilePath $exe -ArgumentList $pdf -PassThru
Remove-Item Env:\PDFDESK_DIAG -ErrorAction SilentlyContinue

for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}

$handle = [IntPtr]$p.MainWindowHandle
if ($handle -eq [IntPtr]::Zero) { throw 'main window not ready' }
Force-Foreground $handle
Start-Sleep -Seconds 3

$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$status = Find-ById $root 'StatusText'
Write-Output "status before reload=$($status.Current.Name)"

# 用 3 页版本覆盖磁盘文件（大小与时间戳都会变）。
Copy-Item $replacement $pdf -Force
Write-Output 'replaced file, waiting for watcher'

$reloadButton = $null
for ($i = 0; $i -lt 16; $i++) {
    Start-Sleep -Milliseconds 500
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $reloadButton = Find-ById $root 'ReloadButton'
    if ($null -ne $reloadButton) { break }
}

if ($null -eq $reloadButton) {
    Write-Output 'FAIL: file change bar did not appear'
} else {
    Write-Output 'info bar shown'
    Save-Shot $handle 'ui-reload-bar.png'
    $reloadButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Seconds 2

    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $status = Find-ById $root 'StatusText'
    Write-Output "status after reload=$($status.Current.Name)"
    Save-Shot $handle 'ui-reload.png'
}

if (Test-Path $log) {
    Write-Output '--- reload diagnostics ---'
    Get-Content $log | Select-String -Pattern 'file stamp|file changed on disk|reloaded |reload failed' | ForEach-Object { $_.Line }
}

if (Test-Path $crash) {
    Write-Output '--- crash.log ---'
    Get-Content $crash -Tail 20
} else {
    Write-Output 'no crash.log'
}

$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
if (-not $p.HasExited) { $p.Kill() }
Write-Output 'closed'
