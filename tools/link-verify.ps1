param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

# 生成带链接注释的样例，然后点击「内部链接」，确认跳到第 2 页。
# 注入方式与 selection-v2.ps1 一致：AttachThreadInput 前台化 + SendInput 绝对坐标。
$ErrorActionPreference = 'Stop'
$base = 'E:\programDevelopment\desktop\PdfDesk'
$shotDir = Join-Path $env:TEMP 'PdfDesk-verify'
New-Item -ItemType Directory -Path $shotDir -Force | Out-Null
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$pdf = "$base\samples\links.pdf"

function New-LinksPdf([string]$path) {
    $content1 = 'BT /F1 24 Tf 72 700 Td (Link page) Tj ET'
    $content2 = 'BT /F1 24 Tf 72 700 Td (Target page) Tj ET'
    function Stream-Obj([string]$c) {
        '<< /Length ' + [Text.Encoding]::ASCII.GetByteCount($c) + " >>`nstream`n" + $c + "`nendstream"
    }
    $objs = @(
        '<< /Type /Catalog /Pages 2 0 R >>',
        '<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 7 0 R >> >> /Contents 4 0 R /Annots [8 0 R 9 0 R] >>',
        (Stream-Obj $content1),
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 7 0 R >> >> /Contents 6 0 R >>',
        (Stream-Obj $content2),
        '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>',
        '<< /Type /Annot /Subtype /Link /Rect [72 680 300 712] /Border [0 0 0] /A << /S /URI /URI (https://example.com/pdfdesk) >> >>',
        '<< /Type /Annot /Subtype /Link /Rect [72 620 300 652] /Border [0 0 0] /Dest [5 0 R /XYZ 0 300 0] >>'
    )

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
    Write-Output "sample=$path"
}

New-LinksPdf $pdf

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type @"
using System;
using System.Runtime.InteropServices;
public class PdfDeskLinkUi {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr processId);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint attach, uint attachTo, bool join);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
    public struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT {
        public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public MOUSEINPUT mi; }
}

public class PdfDeskLinkInput {
    public const uint MOVE = 0x0001;
    public const uint LEFTDOWN = 0x0002;
    public const uint LEFTUP = 0x0004;
    public const uint ABSOLUTE = 0x8000;

    public static PdfDeskLinkUi.INPUT Mouse(uint flags, int x, int y) {
        int screenW = Math.Max(1, PdfDeskLinkUi.GetSystemMetrics(0) - 1);
        int screenH = Math.Max(1, PdfDeskLinkUi.GetSystemMetrics(1) - 1);
        var input = new PdfDeskLinkUi.INPUT { type = 0 };
        input.mi.dx = (int)((long)x * 65535 / screenW);
        input.mi.dy = (int)((long)y * 65535 / screenH);
        input.mi.dwFlags = flags | ABSOLUTE;
        return input;
    }
}
"@

function Force-Foreground([IntPtr]$handle) {
    [PdfDeskLinkUi]::ShowWindow($handle, 9) | Out-Null
    $foreground = [PdfDeskLinkUi]::GetForegroundWindow()
    $currentThread = [PdfDeskLinkUi]::GetCurrentThreadId()
    $foregroundThread = [PdfDeskLinkUi]::GetWindowThreadProcessId($foreground, [IntPtr]::Zero)
    [PdfDeskLinkUi]::AttachThreadInput($currentThread, $foregroundThread, $true) | Out-Null
    [PdfDeskLinkUi]::BringWindowToTop($handle) | Out-Null
    [PdfDeskLinkUi]::SetForegroundWindow($handle) | Out-Null
    [PdfDeskLinkUi]::AttachThreadInput($currentThread, $foregroundThread, $false) | Out-Null
    Start-Sleep -Milliseconds 400
}

$inputSize = [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskLinkUi+INPUT])

function Click-At([int]$x, [int]$y) {
    [PdfDeskLinkUi]::SendInput(2, @(
        [PdfDeskLinkInput]::Mouse([PdfDeskLinkInput]::MOVE, $x, $y),
        [PdfDeskLinkInput]::Mouse([PdfDeskLinkInput]::LEFTDOWN, $x, $y)
    ), $inputSize) | Out-Null
    Start-Sleep -Milliseconds 120
    [PdfDeskLinkUi]::SendInput(1, @(
        [PdfDeskLinkInput]::Mouse([PdfDeskLinkInput]::LEFTUP, $x, $y)
    ), $inputSize) | Out-Null
    Start-Sleep -Milliseconds 500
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

$client = New-Object PdfDeskLinkUi+RECT
[PdfDeskLinkUi]::GetClientRect($handle, [ref]$client) | Out-Null
$origin = New-Object PdfDeskLinkUi+POINT
[PdfDeskLinkUi]::ClientToScreen($handle, [ref]$origin) | Out-Null

$clientWidth = $client.Right - $client.Left
$centerPad = [Math]::Max(0, ($clientWidth - (816 + 24)) / 2)
$pageLeft = 12 + $centerPad
$pageTop = 88 + 12 - 4          # canvas top + padding - restored offset
Write-Output "client=$($clientWidth)x$($client.Bottom - $client.Top) origin=$($origin.X),$($origin.Y) pageLeft=$pageLeft pageTop=$pageTop"

# 先点页面空白处让窗口真正拿到焦点（首次点击可能只用于激活窗口）。
$baseX = [int]($origin.X)
$baseY = [int]($origin.Y)
$baseLeft = [int][Math]::Round($pageLeft)
$baseTop = [int][Math]::Round($pageTop)
Write-Output ("parts baseX={0} baseY={1} left={2} top={3}" -f $baseX, $baseY, $baseLeft, $baseTop)
$blankX = $baseX + $baseLeft + 200
$blankY = $baseY + $baseTop + 400
Force-Foreground $handle
Write-Output "foreground matches=$(([PdfDeskLinkUi]::GetForegroundWindow()) -eq $handle) blank=$blankX,$blankY"

# 内部链接矩形 [72 620 300 652]：视图坐标 x 96..400, y 186.7..229.3，取中间点。
$linkX = $baseX + $baseLeft + 200
$linkY = $baseY + $baseTop + 205
Write-Output "click link at $linkX,$linkY"
[PdfDeskLinkUi]::SendInput(1, @(
    [PdfDeskLinkInput]::Mouse([PdfDeskLinkInput]::MOVE, $linkX, $linkY)
), $inputSize) | Out-Null
Start-Sleep -Milliseconds 200
Click-At $linkX $linkY
Start-Sleep -Seconds 1

# Ctrl+A 全选 + Ctrl+Insert 复制，验证选区覆盖整篇（键盘注入在本环境可用）。
Force-Foreground $handle
[System.Windows.Forms.Clipboard]::Clear()
[PdfDeskLinkUi]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
[PdfDeskLinkUi]::keybd_event(0x41, 0, 0, [UIntPtr]::Zero)
[PdfDeskLinkUi]::keybd_event(0x41, 0, 2, [UIntPtr]::Zero)
[PdfDeskLinkUi]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 600
[PdfDeskLinkUi]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
[PdfDeskLinkUi]::keybd_event(0x2D, 0, 0, [UIntPtr]::Zero)
[PdfDeskLinkUi]::keybd_event(0x2D, 0, 2, [UIntPtr]::Zero)
[PdfDeskLinkUi]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 800
Write-Output "clipboard after Ctrl+A=[$(Get-Clipboard)]"

$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$cond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'StatusText')
$status = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
Write-Output "status after link click=$($status.Current.Name)"

$winRect = New-Object PdfDeskLinkUi+RECT
[PdfDeskLinkUi]::GetWindowRect($handle, [ref]$winRect) | Out-Null
$shot = New-Object System.Drawing.Bitmap(($winRect.Right - $winRect.Left), ($winRect.Bottom - $winRect.Top))
$graphics = [System.Drawing.Graphics]::FromImage($shot)
$hdc = $graphics.GetHdc()
[PdfDeskLinkUi]::PrintWindow($handle, $hdc, 2) | Out-Null
$graphics.ReleaseHdc($hdc)
$graphics.Dispose()
$shot.Save((Join-Path $shotDir 'ui-link.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$shot.Dispose()
Write-Output "screenshot=$(Join-Path $shotDir 'ui-link.png')"

if (Test-Path $log) {
    Write-Output '--- link diagnostics ---'
    Get-Content $log | Select-String -Pattern 'links page=|follow link|double tap|anchor page' | ForEach-Object { $_.Line }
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
