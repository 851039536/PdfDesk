param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

# 拖选到视口底边并保持，验证「边缘自动滚动」能把选区延伸到下一页（第 2 页文字为 Rotated page content）。
$ErrorActionPreference = 'Stop'
$base = 'E:\programDevelopment\desktop\PdfDesk'
$shotDir = Join-Path $env:TEMP 'PdfDesk-verify'
New-Item -ItemType Directory -Path $shotDir -Force | Out-Null
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$sample = "$base\samples\sample.pdf"

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type @"
using System;
using System.Runtime.InteropServices;
public class PdfDeskAutoScrollUi {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr processId);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint attach, uint attachTo, bool join);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT {
        public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public MOUSEINPUT mi; }
}

public class PdfDeskAutoScrollInput {
    public const uint MOVE = 0x0001;
    public const uint LEFTDOWN = 0x0002;
    public const uint LEFTUP = 0x0004;
    public const uint ABSOLUTE = 0x8000;

    public static PdfDeskAutoScrollUi.INPUT Wheel(int x, int y, int delta) {
        var input = Mouse(0x0800, x, y);
        input.mi.mouseData = (uint)delta;
        input.mi.dwFlags = 0x0800 | 0x8000;
        return input;
    }

    public static PdfDeskAutoScrollUi.INPUT Mouse(uint flags, int x, int y) {
        int screenW = Math.Max(1, PdfDeskAutoScrollUi.GetSystemMetrics(0) - 1);
        int screenH = Math.Max(1, PdfDeskAutoScrollUi.GetSystemMetrics(1) - 1);
        var input = new PdfDeskAutoScrollUi.INPUT { type = 0 };
        input.mi.dx = (int)((long)x * 65535 / screenW);
        input.mi.dy = (int)((long)y * 65535 / screenH);
        input.mi.dwFlags = flags | ABSOLUTE;
        return input;
    }
}
"@

function Force-Foreground([IntPtr]$handle) {
    [PdfDeskAutoScrollUi]::ShowWindow($handle, 9) | Out-Null
    $foreground = [PdfDeskAutoScrollUi]::GetForegroundWindow()
    $currentThread = [PdfDeskAutoScrollUi]::GetCurrentThreadId()
    $foregroundThread = [PdfDeskAutoScrollUi]::GetWindowThreadProcessId($foreground, [IntPtr]::Zero)
    [PdfDeskAutoScrollUi]::AttachThreadInput($currentThread, $foregroundThread, $true) | Out-Null
    [PdfDeskAutoScrollUi]::BringWindowToTop($handle) | Out-Null
    [PdfDeskAutoScrollUi]::SetForegroundWindow($handle) | Out-Null
    [PdfDeskAutoScrollUi]::AttachThreadInput($currentThread, $foregroundThread, $false) | Out-Null
    Start-Sleep -Milliseconds 400
}

function Find-ById($parent, [string]$id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $parent.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

$inputSize = [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskAutoScrollUi+INPUT])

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
[PdfDeskAutoScrollUi]::SendInput(2, @(
    [PdfDeskAutoScrollInput]::Mouse([PdfDeskAutoScrollInput]::MOVE, $startX, $startY),
    [PdfDeskAutoScrollInput]::Mouse([PdfDeskAutoScrollInput]::LEFTDOWN, $startX, $startY)
), $inputSize) | Out-Null
Start-Sleep -Milliseconds 150

for ($i = 1; $i -le 8; $i++) {
    $y = [int]($startY + ($endY - $startY) * $i / 8)
    [PdfDeskAutoScrollUi]::SendInput(1, @(
        [PdfDeskAutoScrollInput]::Mouse([PdfDeskAutoScrollInput]::MOVE, $startX, $y)
    ), $inputSize) | Out-Null
    Start-Sleep -Milliseconds 40
}

# 停在边缘 2.5 秒（每 100ms 轻微抖动，模拟真实手不动时的鼠标消息）：
# 边缘自动滚动应当继续推进选区。
for ($i = 0; $i -lt 25; $i++) {
    [PdfDeskAutoScrollUi]::SendInput(1, @(
        [PdfDeskAutoScrollInput]::Mouse([PdfDeskAutoScrollInput]::MOVE, $startX, $endY)
    ), $inputSize) | Out-Null
    Start-Sleep -Milliseconds 100
}

[PdfDeskAutoScrollUi]::SendInput(1, @(
    [PdfDeskAutoScrollInput]::Mouse([PdfDeskAutoScrollInput]::LEFTUP, $startX, $endY)
), $inputSize) | Out-Null
Start-Sleep -Milliseconds 600

[System.Windows.Forms.Clipboard]::Clear()
[PdfDeskAutoScrollUi]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
[PdfDeskAutoScrollUi]::keybd_event(0x2D, 0, 0, [UIntPtr]::Zero)
[PdfDeskAutoScrollUi]::keybd_event(0x2D, 0, 2, [UIntPtr]::Zero)
[PdfDeskAutoScrollUi]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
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

$winRect = New-Object PdfDeskAutoScrollUi+RECT
[PdfDeskAutoScrollUi]::GetWindowRect($handle, [ref]$winRect) | Out-Null
$shot = New-Object System.Drawing.Bitmap(($winRect.Right - $winRect.Left), ($winRect.Bottom - $winRect.Top))
$graphics = [System.Drawing.Graphics]::FromImage($shot)
$hdc = $graphics.GetHdc()
[PdfDeskAutoScrollUi]::PrintWindow($handle, $hdc, 2) | Out-Null
$graphics.ReleaseHdc($hdc)
$graphics.Dispose()
$shot.Save((Join-Path $shotDir 'ui-autoscroll.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$shot.Dispose()
Write-Output "screenshot=$(Join-Path $shotDir 'ui-autoscroll.png')"

$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
if (-not $p.HasExited) { $p.Kill() }
Write-Output 'closed'
