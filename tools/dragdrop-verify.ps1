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
$dropFile = "$base\samples\sample-drop.pdf"
Copy-Item $sample $dropFile -Force

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500
Remove-Item (Join-Path $env:LOCALAPPDATA 'PdfDesk\state.json') -Force -ErrorAction SilentlyContinue



$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$appHandle = [IntPtr]$p.MainWindowHandle
if ($appHandle -eq [IntPtr]::Zero) { throw 'main window not ready' }
[PdfDeskWin32]::SetWindowPos($appHandle, [IntPtr]::Zero, 600, 40, 980, 760, 0x0040) | Out-Null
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
[PdfDeskWin32]::SetWindowPos($explorerHwnd, [IntPtr]::Zero, 0, 40, 590, 760, 0x0040) | Out-Null
[PdfDeskWin32]::SetForegroundWindow($explorerHwnd) | Out-Null
Start-Sleep -Seconds 1

$fileRect = $fileItem.Current.BoundingRectangle
$sourceX = [int]($fileRect.Left + $fileRect.Width / 2)
$sourceY = [int]($fileRect.Top + $fileRect.Height / 2)

# Click once to activate/select the item, then drag from it.
[PdfDeskWin32]::Send([PdfDeskWin32]::MOVE, $sourceX, $sourceY)
Start-Sleep -Milliseconds 250
[PdfDeskWin32]::Send([PdfDeskWin32]::LEFTDOWN, $sourceX, $sourceY)
[PdfDeskWin32]::Send([PdfDeskWin32]::LEFTUP, $sourceX, $sourceY)
Start-Sleep -Milliseconds 500
$fileRect = $fileItem.Current.BoundingRectangle
$sourceX = [int]($fileRect.Left + $fileRect.Width / 2)
$sourceY = [int]($fileRect.Top + $fileRect.Height / 2)
$appRect = New-Object PdfDeskWin32+RECT
[PdfDeskWin32]::GetWindowRect($appHandle, [ref]$appRect) | Out-Null
$targetX = [int](($appRect.Left + $appRect.Right) / 2)
$targetY = [int]($appRect.Top + 260)
Write-Output "drag $sourceX,$sourceY -> $targetX,$targetY"

[PdfDeskWin32]::Send([PdfDeskWin32]::MOVE, $sourceX, $sourceY)
Start-Sleep -Milliseconds 300
[PdfDeskWin32]::Send([PdfDeskWin32]::LEFTDOWN, $sourceX, $sourceY)
Start-Sleep -Milliseconds 200
[PdfDeskWin32]::Send([PdfDeskWin32]::MOVE, $sourceX + 12, $sourceY + 12)
Start-Sleep -Milliseconds 200
for ($step = 1; $step -le 16; $step++) {
    $x = [int]($sourceX + ($targetX - $sourceX) * $step / 16)
    $y = [int]($sourceY + ($targetY - $sourceY) * $step / 16)
    [PdfDeskWin32]::Send([PdfDeskWin32]::MOVE, $x, $y)
    Start-Sleep -Milliseconds 60
}
Start-Sleep -Milliseconds 500
[PdfDeskWin32]::Send([PdfDeskWin32]::LEFTUP, $targetX, $targetY)
Start-Sleep -Seconds 4

Write-Output "tabs after=$(Count-Tabs $appHandle)"
$startup = Join-Path $env:LOCALAPPDATA 'PdfDesk\startup.log'
if (Test-Path $startup) {
    Get-Content $startup | Where-Object { $_ -match 'drop received|drop open' } | ForEach-Object { Write-Output "log: $_" }
}

[PdfDeskWin32]::PostMessage($explorerHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Remove-Item $dropFile -Force -ErrorAction SilentlyContinue
Write-Output 'explorer drag verification finished'
