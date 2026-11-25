param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

# 拖选到视口底边并保持，验证「边缘自动滚动」能把选区延伸到下一页（第 2 页文字为 Rotated page content）。
$ErrorActionPreference = 'Stop'

# Shared Win32/UIA/screenshot helpers.
. (Join-Path $PSScriptRoot 'verify-common.ps1')
$base = Split-Path -Parent $PSScriptRoot
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$sample = "$base\samples\sample.pdf"



$inputSize = [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskWin32+INPUT])

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500
Remove-Item (Join-Path $env:LOCALAPPDATA 'PdfDesk\state.json') -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:LOCALAPPDATA 'PdfDesk\startup.log') -Force -ErrorAction SilentlyContinue

$env:PDFDESK_DIAG = '1'
$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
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
$scroller = Find-ById $root 'Scroller'
$rect = $scroller.Current.BoundingRectangle
Write-Output "scroller=($($rect.X),$($rect.Y)) $($rect.Width)x$($rect.Height)"

$centerPad = [Math]::Max(0, (($rect.Width - 840) / 2))
$pageLeft = $centerPad + 12
$startX = [int]($rect.X + $pageLeft + 200)
$startY = [int]($rect.Y + 110)
$endY = [int]($rect.Y + $rect.Height - 6)
Write-Output "drag ($startX,$startY) -> ($startX,$endY) and hold"

Force-Foreground $handle
[PdfDeskWin32]::SendInput(2, @(
    [PdfDeskWin32]::Mouse([PdfDeskWin32]::MOVE, $startX, $startY),
    [PdfDeskWin32]::Mouse([PdfDeskWin32]::LEFTDOWN, $startX, $startY)
), $inputSize) | Out-Null
Start-Sleep -Milliseconds 150

for ($i = 1; $i -le 8; $i++) {
    $y = [int]($startY + ($endY - $startY) * $i / 8)
    [PdfDeskWin32]::SendInput(1, @(
        [PdfDeskWin32]::Mouse([PdfDeskWin32]::MOVE, $startX, $y)
    ), $inputSize) | Out-Null
    Start-Sleep -Milliseconds 40
}

# 停在边缘 2.5 秒（每 100ms 轻微抖动，模拟真实手不动时的鼠标消息）：
# 边缘自动滚动应当继续推进选区。
for ($i = 0; $i -lt 25; $i++) {
    [PdfDeskWin32]::SendInput(1, @(
        [PdfDeskWin32]::Mouse([PdfDeskWin32]::MOVE, $startX, $endY)
    ), $inputSize) | Out-Null
    Start-Sleep -Milliseconds 100
}

[PdfDeskWin32]::SendInput(1, @(
    [PdfDeskWin32]::Mouse([PdfDeskWin32]::LEFTUP, $startX, $endY)
), $inputSize) | Out-Null
Start-Sleep -Milliseconds 600

[System.Windows.Forms.Clipboard]::Clear()
[PdfDeskWin32]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
[PdfDeskWin32]::keybd_event(0x2D, 0, 0, [UIntPtr]::Zero)
[PdfDeskWin32]::keybd_event(0x2D, 0, 2, [UIntPtr]::Zero)
[PdfDeskWin32]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 800

$text = [string](Get-Clipboard)
Write-Output "clipboard length=$($text.Length)"
Write-Output "clipboard=[$($text -replace "`r?`n", ' | ')]"
if ($text -like '*Rotated page content*') {
    Write-Output 'PASS: selection extended into page 2 via edge auto-scroll'
} else {
    Write-Output 'FAIL: selection did not reach page 2'
}

# 通过页码框回到第 1 页，让刚选中的第 1 页文字（蓝底高亮）出现在可视区里再截图。
Force-Foreground $handle
$nodeRoot = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$pageBox = Find-ById $nodeRoot 'PageBox'
if ($null -ne $pageBox) {
    $pageBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('1')
    $pageBox.SetFocus()
    Start-Sleep -Milliseconds 200
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
    Start-Sleep -Milliseconds 900
}

$status = Find-ById $root 'StatusText'
Write-Output "status=$($status.Current.Name)"

Save-Shot $handle 'ui-autoscroll.png'

$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
if (-not $p.HasExited) { $p.Kill() }
Write-Output 'closed'
