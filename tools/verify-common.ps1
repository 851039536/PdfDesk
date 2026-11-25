# tools/verify-common.ps1
#
# Shared helpers for the *-verify.ps1 scripts: Win32 P/Invoke, UIA lookup,
# window screenshots and mouse clicks.
# Usage (right after $ErrorActionPreference in the calling script):
#   . (Join-Path $PSScriptRoot 'verify-common.ps1')
#
# Conventions:
#   - Screenshots go to %TEMP%\PdfDesk-verify\ only, never into the repo (AGENTS.md).
#   - Every P/Invoke is declared here once; scripts must not use Add-Type heredocs.
#   - Keep comments in English: Windows PowerShell 5.1 decodes BOM-less scripts as
#     ANSI and CJK comments can swallow the following line.

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

# Dot-sourcing twice in one session would fail with "type already exists".
if (-not ('PdfDeskWin32' -as [type])) {
    Add-Type @"
using System;
using System.Runtime.InteropServices;

public class PdfDeskWin32 {
    public const uint MOVE = 0x0001;
    public const uint LEFTDOWN = 0x0002;
    public const uint LEFTUP = 0x0004;
    public const uint WHEEL = 0x0800;
    public const uint ABSOLUTE = 0x8000;

    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr processId);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint attach, uint attachTo, bool join);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
    public struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT {
        public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public MOUSEINPUT mi; }

    public static INPUT Mouse(uint flags, int x, int y) {
        int screenW = Math.Max(1, GetSystemMetrics(0) - 1);
        int screenH = Math.Max(1, GetSystemMetrics(1) - 1);
        var input = new INPUT { type = 0 };
        input.mi.dx = (int)((long)x * 65535 / screenW);
        input.mi.dy = (int)((long)y * 65535 / screenH);
        input.mi.dwFlags = flags | ABSOLUTE;
        return input;
    }

    public static INPUT Wheel(int x, int y, int delta) {
        var input = Mouse(WHEEL, x, y);
        input.mi.mouseData = (uint)delta;
        input.mi.dwFlags = WHEEL | ABSOLUTE;
        return input;
    }

    // Drag helper: one press-or-move event; the caller owns the timing.
    public static void Send(uint flags, int x, int y) {
        SendInput(1, new[] { Mouse(flags, x, y) }, Marshal.SizeOf(typeof(INPUT)));
    }

    // Wheel without moving the cursor (matches the old ui-verify behavior).
    public static void SendWheel(int x, int y, int delta) {
        var input = Mouse(WHEEL, x, y);
        input.mi.mouseData = (uint)delta;
        input.mi.dwFlags = WHEEL;
        SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
    }
}
"@
}

function Get-VerifyShotDir {
    $directory = Join-Path $env:TEMP 'PdfDesk-verify'
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    return $directory
}

function Find-ById($parent, [string]$id) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $parent.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Force-Foreground([IntPtr]$handle) {
    [PdfDeskWin32]::ShowWindow($handle, 9) | Out-Null
    $foreground = [PdfDeskWin32]::GetForegroundWindow()
    $currentThread = [PdfDeskWin32]::GetCurrentThreadId()
    $foregroundThread = [PdfDeskWin32]::GetWindowThreadProcessId($foreground, [IntPtr]::Zero)
    [PdfDeskWin32]::AttachThreadInput($currentThread, $foregroundThread, $true) | Out-Null
    [PdfDeskWin32]::BringWindowToTop($handle) | Out-Null
    [PdfDeskWin32]::SetForegroundWindow($handle) | Out-Null
    [PdfDeskWin32]::AttachThreadInput($currentThread, $foregroundThread, $false) | Out-Null
    Start-Sleep -Milliseconds 400
}

# PrintWindow by default (works for occluded windows); -FromScreen for real screen pixels.
function Save-Shot([IntPtr]$handle, [string]$name, [switch]$FromScreen) {
    $rect = New-Object PdfDeskWin32+RECT
    [PdfDeskWin32]::GetWindowRect($handle, [ref]$rect) | Out-Null
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    if ($width -le 0 -or $height -le 0) { return }

    $bitmap = New-Object System.Drawing.Bitmap($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    if ($FromScreen) {
        [PdfDeskWin32]::SetForegroundWindow($handle) | Out-Null
        Start-Sleep -Milliseconds 400
        $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, $bitmap.Size)
    } else {
        $hdc = $graphics.GetHdc()
        [PdfDeskWin32]::PrintWindow($handle, $hdc, 2) | Out-Null
        $graphics.ReleaseHdc($hdc)
    }

    $graphics.Dispose()
    $path = Join-Path (Get-VerifyShotDir) $name
    $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    Write-Output "saved $path"
}

function Save-WindowShot([IntPtr]$handle, [string]$name) {
    Save-Shot -handle $handle -name $name
}

function Click-At([int]$x, [int]$y) {
    $inputSize = [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskWin32+INPUT])
    [PdfDeskWin32]::SendInput(2, @(
        [PdfDeskWin32]::Mouse([PdfDeskWin32]::MOVE, $x, $y),
        [PdfDeskWin32]::Mouse([PdfDeskWin32]::LEFTDOWN, $x, $y)
    ), $inputSize) | Out-Null
    Start-Sleep -Milliseconds 120
    [PdfDeskWin32]::SendInput(1, @(
        [PdfDeskWin32]::Mouse([PdfDeskWin32]::LEFTUP, $x, $y)
    ), $inputSize) | Out-Null
    Start-Sleep -Milliseconds 500
}

function Count-Tabs([IntPtr]$handle) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $list = Find-ById $root 'TabListView'
    if ($null -eq $list) { return -1 }
    return $list.FindAll(
        [System.Windows.Automation.TreeScope]::Children,
        [System.Windows.Automation.Condition]::TrueCondition).Count
}
