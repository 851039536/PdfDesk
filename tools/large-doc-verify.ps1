param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [string]$SamplePath = ''
)

$ErrorActionPreference = 'Stop'

# Shared Win32/UIA/screenshot helpers.
. (Join-Path $PSScriptRoot 'verify-common.ps1')
$base = Split-Path -Parent $PSScriptRoot
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$large = if ($SamplePath) { $SamplePath } else { "$base\samples\large-2000.pdf" }
if (-not (Test-Path $large)) {
    dotnet run --project "$base\tools\PdfDesk.Bench" -c $Configuration -- --make-large $large 2000 | Out-Null
}

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500
Remove-Item (Join-Path $env:LOCALAPPDATA 'PdfDesk\state.json') -Force -ErrorAction SilentlyContinue



$p = Start-Process -FilePath $exe -ArgumentList $large -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$handle = [IntPtr]$p.MainWindowHandle
if ($handle -eq [IntPtr]::Zero) { throw 'main window not ready' }
[PdfDeskWin32]::SetForegroundWindow($handle) | Out-Null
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
