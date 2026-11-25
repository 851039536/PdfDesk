param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'

# Shared Win32/UIA/screenshot helpers.
. (Join-Path $PSScriptRoot 'verify-common.ps1')
$base = Split-Path -Parent $PSScriptRoot
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$sample = "$base\samples\sample.pdf"
$target = "$base\samples\sample-open.pdf"
Copy-Item $sample $target -Force

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500
Remove-Item (Join-Path $env:LOCALAPPDATA 'PdfDesk\state.json') -Force -ErrorAction SilentlyContinue



$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$handle = [IntPtr]$p.MainWindowHandle
[PdfDeskWin32]::SetForegroundWindow($handle) | Out-Null
Start-Sleep -Seconds 3
Write-Output "tabs before=$(Count-Tabs $handle)"

[PdfDeskWin32]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
[PdfDeskWin32]::keybd_event(0x4F, 0, 0, [UIntPtr]::Zero)
[PdfDeskWin32]::keybd_event(0x4F, 0, 2, [UIntPtr]::Zero)
[PdfDeskWin32]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Seconds 3

$picker = [PdfDeskWin32]::GetForegroundWindow()
[PdfDeskWin32]::SetForegroundWindow($picker) | Out-Null
Start-Sleep -Milliseconds 500
Write-Output "picker hwnd=$picker"

# Ctrl+L, type full path, Enter twice (navigate + open).
[PdfDeskWin32]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
[PdfDeskWin32]::keybd_event(0x4C, 0, 0, [UIntPtr]::Zero)
[PdfDeskWin32]::keybd_event(0x4C, 0, 2, [UIntPtr]::Zero)
[PdfDeskWin32]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 500
[System.Windows.Forms.SendKeys]::SendWait($target)
Start-Sleep -Milliseconds 600
[System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
Start-Sleep -Seconds 2
[System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
Start-Sleep -Seconds 4
Write-Output "tabs after Ctrl+L path=$(Count-Tabs $handle)"

$root = [System.Windows.Automation.AutomationElement]::RootElement
$stillOpen = Find-ById $root '1148'
Write-Output "picker still open=$($null -ne $stillOpen)"
if ($null -ne $stillOpen) {
    [System.Windows.Forms.SendKeys]::SendWait($target)
    Start-Sleep -Milliseconds 500
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
    Start-Sleep -Seconds 3
    Write-Output "tabs after direct type=$(Count-Tabs $handle)"
    [PdfDeskWin32]::keybd_event(0x1B, 0, 0, [UIntPtr]::Zero)
    [PdfDeskWin32]::keybd_event(0x1B, 0, 2, [UIntPtr]::Zero)
}

$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Remove-Item $target -Force -ErrorAction SilentlyContinue
Write-Output 'picker ctrl+l verification finished'
