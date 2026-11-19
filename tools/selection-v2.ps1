param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$base = 'E:\programDevelopment\desktop\PdfDesk'
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$sample = "$base\samples\sample.pdf"

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500
$state = Join-Path $env:LOCALAPPDATA 'PdfDesk\state.json'
Remove-Item $state -Force -ErrorAction SilentlyContinue
$startup = Join-Path $env:LOCALAPPDATA 'PdfDesk\startup.log'
Remove-Item $startup -Force -ErrorAction SilentlyContinue
$env:PDFDESK_DIAG = '1'

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type @"
using System;
using System.Runtime.InteropServices;
public class PdfDeskInput {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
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
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
    public struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT {
        public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public MOUSEINPUT mi; }
}

public class InputBuilder {
    public const uint MOVE = 0x0001;
    public const uint LEFTDOWN = 0x0002;
    public const uint LEFTUP = 0x0004;
    public const uint ABSOLUTE = 0x8000;

    public static PdfDeskInput.INPUT Mouse(uint flags, int x, int y) {
        int screenW = Math.Max(1, PdfDeskInput.GetSystemMetrics(0) - 1);
        int screenH = Math.Max(1, PdfDeskInput.GetSystemMetrics(1) - 1);
        var input = new PdfDeskInput.INPUT { type = 0 };
        input.mi.dx = (int)((long)x * 65535 / screenW);
        input.mi.dy = (int)((long)y * 65535 / screenH);
        input.mi.dwFlags = flags | ABSOLUTE;
        return input;
    }
}
"@

function Force-Foreground([IntPtr]$handle) {
    [PdfDeskInput]::ShowWindow($handle, 9) | Out-Null
    $foreground = [PdfDeskInput]::GetForegroundWindow()
    $currentThread = [PdfDeskInput]::GetCurrentThreadId()
    $foregroundThread = [PdfDeskInput]::GetWindowThreadProcessId($foreground, [IntPtr]::Zero)
    [PdfDeskInput]::AttachThreadInput($currentThread, $foregroundThread, $true) | Out-Null
    [PdfDeskInput]::BringWindowToTop($handle) | Out-Null
    [PdfDeskInput]::SetForegroundWindow($handle) | Out-Null
    [PdfDeskInput]::AttachThreadInput($currentThread, $foregroundThread, $false) | Out-Null
    Start-Sleep -Milliseconds 400
}

$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$handle = [IntPtr]$p.MainWindowHandle
if ($handle -eq [IntPtr]::Zero) { throw 'main window not ready' }
Force-Foreground $handle
Start-Sleep -Seconds 3

$foreground = [PdfDeskInput]::GetForegroundWindow()
Write-Output "foreground matches=$($foreground -eq $handle)"

$client = New-Object PdfDeskInput+RECT
[PdfDeskInput]::GetClientRect($handle, [ref]$client) | Out-Null
$origin = New-Object PdfDeskInput+POINT
$origin.X = 0
$origin.Y = 0
[PdfDeskInput]::ClientToScreen($handle, [ref]$origin) | Out-Null

$clientWidth = $client.Right - $client.Left
$pageWidth = 816.0
$centerPad = [Math]::Max(0, ($clientWidth - ($pageWidth + 24)) / 2)
$pageLeft = 12 + $centerPad
$canvasTop = 88.0
$pageTop = $canvasTop + 12
$lineCenter = 118.0

$x1 = [int]($origin.X + $pageLeft + 96 + 10)
$x2 = $x1 + 300
$y = [int]($origin.Y + $pageTop + $lineCenter)
Write-Output "drag screen $x1,$y -> $x2,$y (client width=$clientWidth, origin=$($origin.X),$($origin.Y))"

# focus click
[PdfDeskInput]::SendInput(2, @(
    [InputBuilder]::Mouse([InputBuilder]::MOVE, $x1, $y),
    [InputBuilder]::Mouse([InputBuilder]::LEFTDOWN, $x1, $y)
), [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskInput+INPUT])) | Out-Null
Start-Sleep -Milliseconds 150
[PdfDeskInput]::SendInput(1, @(
    [InputBuilder]::Mouse([InputBuilder]::LEFTUP, $x1, $y)
), [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskInput+INPUT])) | Out-Null
Start-Sleep -Milliseconds 300

# drag selection
[PdfDeskInput]::SendInput(2, @(
    [InputBuilder]::Mouse([InputBuilder]::MOVE, $x1, $y),
    [InputBuilder]::Mouse([InputBuilder]::LEFTDOWN, $x1, $y)
), [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskInput+INPUT])) | Out-Null
for ($i = 1; $i -le 12; $i++) {
    $x = [int]($x1 + ($x2 - $x1) * $i / 12)
    [PdfDeskInput]::SendInput(1, @(
        [InputBuilder]::Mouse([InputBuilder]::MOVE, $x, $y)
    ), [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskInput+INPUT])) | Out-Null
    Start-Sleep -Milliseconds 80
}
[PdfDeskInput]::SendInput(1, @(
    [InputBuilder]::Mouse([PdfDeskInput]::LEFTUP, $x2, $y)
), [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskInput+INPUT])) | Out-Null
Start-Sleep -Milliseconds 600

# Ctrl+Insert accelerator (same copy path, not blocked like Ctrl+C).
[PdfDeskInput]::SetForegroundWindow($handle) | Out-Null
Start-Sleep -Milliseconds 400
[System.Windows.Forms.Clipboard]::Clear()
[PdfDeskInput]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskInput]::keybd_event(0x2D, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskInput]::keybd_event(0x2D, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskInput]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 800
Write-Output "clipboard via Ctrl+Insert=[$(Get-Clipboard)]"

# Ctrl+C accelerator.
[PdfDeskInput]::SetForegroundWindow($handle) | Out-Null
Start-Sleep -Milliseconds 400
Write-Output "foreground before Ctrl+C=$(([PdfDeskInput]::GetForegroundWindow()) -eq $handle)"
$shell = New-Object -ComObject WScript.Shell
$shell.AppActivate($p.Id) | Out-Null
Start-Sleep -Milliseconds 300
[System.Windows.Forms.Clipboard]::Clear()
[PdfDeskInput]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskInput]::keybd_event(0x43, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskInput]::keybd_event(0x43, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskInput]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 800
$clipAccelerator = Get-Clipboard
Write-Output "clipboard via Ctrl+C=[$clipAccelerator]"

# Copy toolbar button fallback.
$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$copyCondition = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CopyButton')
$copyButton = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $copyCondition)
Write-Output "copy button found=$($null -ne $copyButton)"
if ($null -ne $copyButton) {
    [System.Windows.Forms.Clipboard]::Clear()
    $copyButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 800
}
$clip = Get-Clipboard
Write-Output "clipboard via button=[$clip]"

if (Test-Path $startup) {
    Get-Content $startup -Tail 15 | Where-Object { $_ -match 'diag:|First draw' } | ForEach-Object { Write-Output "log: $_" }
}

$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Remove-Item Env:\PDFDESK_DIAG -ErrorAction SilentlyContinue
Write-Output 'selection v2 finished'
