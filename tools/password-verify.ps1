param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$base = 'E:\programDevelopment\desktop\PdfDesk'
$shotDir = Join-Path $env:TEMP 'PdfDesk-verify'
New-Item -ItemType Directory -Path $shotDir -Force | Out-Null
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$sample = "$base\tests\PdfDesk.Integration.Tests\fixtures\encrypted.pdf"

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500
$state = Join-Path $env:LOCALAPPDATA 'PdfDesk\state.json'
if (Test-Path $state) { Remove-Item $state -Force }

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type @"
using System;
using System.Runtime.InteropServices;
public class PdfDeskPwd {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr processId);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint attach, uint attachTo, bool join);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
}
"@

function Force-Foreground([IntPtr]$handle) {
    [PdfDeskPwd]::ShowWindow($handle, 9) | Out-Null
    $foreground = [PdfDeskPwd]::GetForegroundWindow()
    $currentThread = [PdfDeskPwd]::GetCurrentThreadId()
    $foregroundThread = [PdfDeskPwd]::GetWindowThreadProcessId($foreground, [IntPtr]::Zero)
    [PdfDeskPwd]::AttachThreadInput($currentThread, $foregroundThread, $true) | Out-Null
    [PdfDeskPwd]::BringWindowToTop($handle) | Out-Null
    [PdfDeskPwd]::SetForegroundWindow($handle) | Out-Null
    [PdfDeskPwd]::AttachThreadInput($currentThread, $foregroundThread, $false) | Out-Null
    Start-Sleep -Milliseconds 300
}

function Save-Shot([IntPtr]$handle, [string]$name) {
    $rect = New-Object PdfDeskPwd+RECT
    [PdfDeskPwd]::GetWindowRect($handle, [ref]$rect) | Out-Null
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    if ($width -le 0 -or $height -le 0) { return }
    $bitmap = New-Object System.Drawing.Bitmap($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $hdc = $graphics.GetHdc()
    [PdfDeskPwd]::PrintWindow($handle, $hdc, 2) | Out-Null
    $graphics.ReleaseHdc($hdc)
    $graphics.Dispose()
    $path = Join-Path $shotDir $name
    $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    Write-Output "saved $path"
}

function Find-ById([System.Windows.Automation.AutomationElement]$root, [string]$id) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$handle = [IntPtr]$p.MainWindowHandle
if ($handle -eq [IntPtr]::Zero) { throw 'main window not ready' }
Force-Foreground $handle
Start-Sleep -Seconds 2

$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$passwordBox = Find-ById $root 'PasswordBox'
Write-Output "password dialog visible=$($null -ne $passwordBox)"
if ($null -eq $passwordBox) {
    $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    $ids = @()
    foreach ($element in $all) { if ($element.Current.AutomationId) { $ids += $element.Current.AutomationId } }
    Write-Output "uia ids=$($ids -join ',')"
    throw 'password box not found'
}

Save-Shot $handle 'ui-password-prompt.png'

# Wrong password first.
$passwordBox.SetFocus()
Start-Sleep -Milliseconds 200
[System.Windows.Forms.SendKeys]::SendWait('wrong')
[System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
Start-Sleep -Seconds 2
$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$stillOpen = Find-ById $root 'PasswordBox'
Write-Output "dialog after wrong password=$($null -ne $stillOpen)"
Save-Shot $handle 'ui-password-wrong.png'

# Correct password.
if ($null -ne $stillOpen) {
    $stillOpen.SetFocus()
    Start-Sleep -Milliseconds 200
    [System.Windows.Forms.SendKeys]::SendWait('secret')
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
    Start-Sleep -Seconds 3
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $closed = $null -eq (Find-ById $root 'PasswordBox')
    Write-Output "dialog after correct password still open=$(-not $closed)"
    Save-Shot $handle 'ui-password-open.png'
}

$startup = Join-Path $env:LOCALAPPDATA 'PdfDesk\startup.log'
if (Test-Path $startup) {
    Get-Content $startup -Tail 8 | ForEach-Object { Write-Output "log: $_" }
}

$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Write-Output 'password verification finished'
