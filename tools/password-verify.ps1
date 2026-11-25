param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'

# Shared Win32/UIA/screenshot helpers.
. (Join-Path $PSScriptRoot 'verify-common.ps1')
$base = Split-Path -Parent $PSScriptRoot
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$sample = "$base\tests\PdfDesk.Integration.Tests\fixtures\encrypted.pdf"

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500
$state = Join-Path $env:LOCALAPPDATA 'PdfDesk\state.json'
if (Test-Path $state) { Remove-Item $state -Force }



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
