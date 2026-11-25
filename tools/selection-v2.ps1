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

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500
$state = Join-Path $env:LOCALAPPDATA 'PdfDesk\state.json'
Remove-Item $state -Force -ErrorAction SilentlyContinue
$startup = Join-Path $env:LOCALAPPDATA 'PdfDesk\startup.log'
Remove-Item $startup -Force -ErrorAction SilentlyContinue
$env:PDFDESK_DIAG = '1'



$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$handle = [IntPtr]$p.MainWindowHandle
if ($handle -eq [IntPtr]::Zero) { throw 'main window not ready' }
Force-Foreground $handle
Start-Sleep -Seconds 3

$foreground = [PdfDeskWin32]::GetForegroundWindow()
Write-Output "foreground matches=$($foreground -eq $handle)"

$client = New-Object PdfDeskWin32+RECT
[PdfDeskWin32]::GetClientRect($handle, [ref]$client) | Out-Null
$origin = New-Object PdfDeskWin32+POINT
$origin.X = 0
$origin.Y = 0
[PdfDeskWin32]::ClientToScreen($handle, [ref]$origin) | Out-Null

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
[PdfDeskWin32]::SendInput(2, @(
    [PdfDeskWin32]::Mouse([PdfDeskWin32]::MOVE, $x1, $y),
    [PdfDeskWin32]::Mouse([PdfDeskWin32]::LEFTDOWN, $x1, $y)
), [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskWin32+INPUT])) | Out-Null
Start-Sleep -Milliseconds 150
[PdfDeskWin32]::SendInput(1, @(
    [PdfDeskWin32]::Mouse([PdfDeskWin32]::LEFTUP, $x1, $y)
), [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskWin32+INPUT])) | Out-Null
Start-Sleep -Milliseconds 300

# drag selection
[PdfDeskWin32]::SendInput(2, @(
    [PdfDeskWin32]::Mouse([PdfDeskWin32]::MOVE, $x1, $y),
    [PdfDeskWin32]::Mouse([PdfDeskWin32]::LEFTDOWN, $x1, $y)
), [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskWin32+INPUT])) | Out-Null
for ($i = 1; $i -le 12; $i++) {
    $x = [int]($x1 + ($x2 - $x1) * $i / 12)
    [PdfDeskWin32]::SendInput(1, @(
        [PdfDeskWin32]::Mouse([PdfDeskWin32]::MOVE, $x, $y)
    ), [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskWin32+INPUT])) | Out-Null
    Start-Sleep -Milliseconds 80
}
[PdfDeskWin32]::SendInput(1, @(
    [PdfDeskWin32]::Mouse([PdfDeskWin32]::LEFTUP, $x2, $y)
), [System.Runtime.InteropServices.Marshal]::SizeOf([type][PdfDeskWin32+INPUT])) | Out-Null
Start-Sleep -Milliseconds 600

# Ctrl+Insert accelerator (same copy path, not blocked like Ctrl+C).
[PdfDeskWin32]::SetForegroundWindow($handle) | Out-Null
Start-Sleep -Milliseconds 400
[System.Windows.Forms.Clipboard]::Clear()
[PdfDeskWin32]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskWin32]::keybd_event(0x2D, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskWin32]::keybd_event(0x2D, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskWin32]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 800
Write-Output "clipboard via Ctrl+Insert=[$(Get-Clipboard)]"

# Ctrl+C accelerator.
[PdfDeskWin32]::SetForegroundWindow($handle) | Out-Null
Start-Sleep -Milliseconds 400
Write-Output "foreground before Ctrl+C=$(([PdfDeskWin32]::GetForegroundWindow()) -eq $handle)"
$shell = New-Object -ComObject WScript.Shell
$shell.AppActivate($p.Id) | Out-Null
Start-Sleep -Milliseconds 300
[System.Windows.Forms.Clipboard]::Clear()
[PdfDeskWin32]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskWin32]::keybd_event(0x43, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskWin32]::keybd_event(0x43, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskWin32]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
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
