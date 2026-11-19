param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$base = 'E:\programDevelopment\desktop\PdfDesk'
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$sample = "$base\samples\sample.pdf"
$dropFile = "$base\samples\sample-drop.pdf"
Copy-Item $sample $dropFile -Force

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500
Remove-Item (Join-Path $env:LOCALAPPDATA 'PdfDesk\state.json') -Force -ErrorAction SilentlyContinue

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type @"
using System;
using System.Runtime.InteropServices;
public class ExplorerDrag {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT {
        public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public MOUSEINPUT mi; }
}

public class ExplorerInput {
    public const uint MOVE = 0x0001;
    public const uint LEFTDOWN = 0x0002;
    public const uint LEFTUP = 0x0004;
    public const uint ABSOLUTE = 0x8000;

    public static ExplorerDrag.INPUT Mouse(uint flags, int x, int y) {
        int screenW = Math.Max(1, ExplorerDrag.GetSystemMetrics(0) - 1);
        int screenH = Math.Max(1, ExplorerDrag.GetSystemMetrics(1) - 1);
        var input = new ExplorerDrag.INPUT { type = 0 };
        input.mi.dx = (int)((long)x * 65535 / screenW);
        input.mi.dy = (int)((long)y * 65535 / screenH);
        input.mi.dwFlags = flags | ABSOLUTE;
        return input;
    }

    public static void Send(uint flags, int x, int y) {
        ExplorerDrag.SendInput(1, new[] { Mouse(flags, x, y) },
            Marshal.SizeOf(typeof(ExplorerDrag.INPUT)));
    }
}
"@

function Find-ById([System.Windows.Automation.AutomationElement]$root, [string]$id) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Count-Tabs([IntPtr]$handle) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $list = Find-ById $root 'TabListView'
    if ($null -eq $list) { return -1 }
    return $list.FindAll([System.Windows.Automation.TreeScope]::Children,
        [System.Windows.Automation.Condition]::TrueCondition).Count
}

$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$appHandle = [IntPtr]$p.MainWindowHandle
if ($appHandle -eq [IntPtr]::Zero) { throw 'main window not ready' }
[ExplorerDrag]::SetWindowPos($appHandle, [IntPtr]::Zero, 600, 40, 980, 760, 0x0040) | Out-Null
Start-Sleep -Seconds 3
Write-Output "tabs before=$(Count-Tabs $appHandle)"

Start-Process explorer.exe -ArgumentList "/select,`"$dropFile`"" | Out-Null
Start-Sleep -Seconds 4

$rootElement = [System.Windows.Automation.AutomationElement]::RootElement
$fileCondition = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::NameProperty, 'sample-drop.pdf')
$fileItem = $rootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $fileCondition)
if ($null -eq $fileItem) { throw 'explorer file item not found' }

$walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
$node = $fileItem
for ($i = 0; $i -lt 12; $i++) {
    if ($node.Current.ControlType -eq [System.Windows.Automation.ControlType]::Window) { break }
    $node = $walker.GetParent($node)
    if ($null -eq $node) { break }
}
$explorerHwnd = [IntPtr]$node.Current.NativeWindowHandle
Write-Output "explorer hwnd=$explorerHwnd"
[ExplorerDrag]::SetWindowPos($explorerHwnd, [IntPtr]::Zero, 0, 40, 590, 760, 0x0040) | Out-Null
[ExplorerDrag]::SetForegroundWindow($explorerHwnd) | Out-Null
Start-Sleep -Seconds 1

$fileRect = $fileItem.Current.BoundingRectangle
$sourceX = [int]($fileRect.Left + $fileRect.Width / 2)
$sourceY = [int]($fileRect.Top + $fileRect.Height / 2)

# Click once to activate/select the item, then drag from it.
[ExplorerInput]::Send([ExplorerInput]::MOVE, $sourceX, $sourceY)
Start-Sleep -Milliseconds 250
[ExplorerInput]::Send([ExplorerInput]::LEFTDOWN, $sourceX, $sourceY)
[ExplorerInput]::Send([ExplorerInput]::LEFTUP, $sourceX, $sourceY)
Start-Sleep -Milliseconds 500
$fileRect = $fileItem.Current.BoundingRectangle
$sourceX = [int]($fileRect.Left + $fileRect.Width / 2)
$sourceY = [int]($fileRect.Top + $fileRect.Height / 2)
$appRect = New-Object ExplorerDrag+RECT
[ExplorerDrag]::GetWindowRect($appHandle, [ref]$appRect) | Out-Null
$targetX = [int](($appRect.Left + $appRect.Right) / 2)
$targetY = [int]($appRect.Top + 260)
Write-Output "drag $sourceX,$sourceY -> $targetX,$targetY"

[ExplorerInput]::Send([ExplorerInput]::MOVE, $sourceX, $sourceY)
Start-Sleep -Milliseconds 300
[ExplorerInput]::Send([ExplorerInput]::LEFTDOWN, $sourceX, $sourceY)
Start-Sleep -Milliseconds 200
[ExplorerInput]::Send([ExplorerInput]::MOVE, $sourceX + 12, $sourceY + 12)
Start-Sleep -Milliseconds 200
for ($step = 1; $step -le 16; $step++) {
    $x = [int]($sourceX + ($targetX - $sourceX) * $step / 16)
    $y = [int]($sourceY + ($targetY - $sourceY) * $step / 16)
    [ExplorerInput]::Send([ExplorerInput]::MOVE, $x, $y)
    Start-Sleep -Milliseconds 60
}
Start-Sleep -Milliseconds 500
[ExplorerInput]::Send([ExplorerInput]::LEFTUP, $targetX, $targetY)
Start-Sleep -Seconds 4

Write-Output "tabs after=$(Count-Tabs $appHandle)"
$startup = Join-Path $env:LOCALAPPDATA 'PdfDesk\startup.log'
if (Test-Path $startup) {
    Get-Content $startup | Where-Object { $_ -match 'drop received|drop open' } | ForEach-Object { Write-Output "log: $_" }
}

[ExplorerDrag]::PostMessage($explorerHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Remove-Item $dropFile -Force -ErrorAction SilentlyContinue
Write-Output 'explorer drag verification finished'
