param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [string]$SamplePath = ''
)

$ErrorActionPreference = 'Stop'
$base = 'E:\programDevelopment\desktop\PdfDesk'
$shotDir = Join-Path $env:TEMP 'PdfDesk-verify'
New-Item -ItemType Directory -Path $shotDir -Force | Out-Null
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$large = if ($SamplePath) { $SamplePath } else { "$base\samples\large-2000.pdf" }
if (-not (Test-Path $large)) {
    dotnet run --project "$base\tools\PdfDesk.Bench" -c $Configuration -- --make-large $large 2000 | Out-Null
}

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500
Remove-Item (Join-Path $env:LOCALAPPDATA 'PdfDesk\state.json') -Force -ErrorAction SilentlyContinue

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type @"
using System;
using System.Runtime.InteropServices;
public class LargeDoc {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
}
"@

function Find-ById([System.Windows.Automation.AutomationElement]$root, [string]$id) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Save-Shot([IntPtr]$handle, [string]$name) {
    $rect = New-Object LargeDoc+RECT
    [LargeDoc]::GetWindowRect($handle, [ref]$rect) | Out-Null
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    $bitmap = New-Object System.Drawing.Bitmap($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    [LargeDoc]::SetForegroundWindow($handle) | Out-Null
    Start-Sleep -Milliseconds 400
    $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, $bitmap.Size)
    $graphics.Dispose()
    $path = Join-Path $shotDir $name
    $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    Write-Output "saved $path"
}

$p = Start-Process -FilePath $exe -ArgumentList $large -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$handle = [IntPtr]$p.MainWindowHandle
if ($handle -eq [IntPtr]::Zero) { throw 'main window not ready' }
[LargeDoc]::SetForegroundWindow($handle) | Out-Null
Start-Sleep -Seconds 3

$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$pageBox = Find-ById $root 'PageBox'
$pageBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('2000')
$pageBox.SetFocus()
Start-Sleep -Milliseconds 200
[System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
Start-Sleep -Seconds 5

$status = Find-ById $root 'StatusText'
Write-Output "status after jump to 2000=$($status.Current.Name)"
$p.Refresh()
Write-Output "private MB=$([int]($p.PrivateMemorySize64 / 1MB))"
Save-Shot $handle 'ui-large-page2000.png'

$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Write-Output 'large document verification finished'
