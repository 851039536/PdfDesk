param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [double]$Zoom = 1.0,
    [int]$Rotation = 0,
    [int]$PageIndex = 1,
    [string]$OutName = 'ui-restore-page2.png'
)

$ErrorActionPreference = 'Stop'

# Shared Win32/UIA/screenshot helpers.
. (Join-Path $PSScriptRoot 'verify-common.ps1')
$base = Split-Path -Parent $PSScriptRoot
$shotDir = Join-Path $env:TEMP 'PdfDesk-verify'
New-Item -ItemType Directory -Path $shotDir -Force | Out-Null
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$sample = "$base\samples\sample.pdf"

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500

$dir = Join-Path $env:LOCALAPPDATA 'PdfDesk'
New-Item -ItemType Directory -Path $dir -Force | Out-Null
$statePath = Join-Path $dir 'state.json'

# 这个脚本会用种子数据覆盖 state.json，跑完必须还原，别把用户的最近文件/阅读位置冲掉。
$stateBackup = Join-Path $shotDir 'state.backup.json'
$hadState = Test-Path $statePath
if ($hadState) { Copy-Item $statePath $stateBackup -Force }
trap {
    if ($hadState) { Copy-Item $stateBackup $statePath -Force } else { Remove-Item $statePath -Force -ErrorAction SilentlyContinue }
    Write-Output "state.json restored after error"
    break
}
$fullPath = (Resolve-Path $sample).Path
$state = [ordered]@{
    RecentFiles = @($fullPath)
    Positions = [ordered]@{
        $fullPath = [ordered]@{ Zoom = $Zoom; PageIndex = $PageIndex; ScrollOffset = 0.0; Rotation = $Rotation }
    }
}
$state | ConvertTo-Json -Depth 5 | Set-Content -Path $statePath -Encoding UTF8
Write-Output "seeded $statePath"


$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$handle = [IntPtr]$p.MainWindowHandle
Start-Sleep -Seconds 3

$rect = New-Object PdfDeskWin32+RECT
[PdfDeskWin32]::GetWindowRect($handle, [ref]$rect) | Out-Null
$width = $rect.Right - $rect.Left
$height = $rect.Bottom - $rect.Top
$bitmap = New-Object System.Drawing.Bitmap($width, $height)
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
$hdc = $graphics.GetHdc()
[PdfDeskWin32]::PrintWindow($handle, $hdc, 2) | Out-Null
$graphics.ReleaseHdc($hdc)
$graphics.Dispose()
$shot = Join-Path $shotDir $OutName
$bitmap.Save($shot, [System.Drawing.Imaging.ImageFormat]::Png)
$bitmap.Dispose()
Write-Output "saved $shot"

$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
if ($hadState) {
    Copy-Item $stateBackup $statePath -Force
    Write-Output "state.json restored"
} else {
    Remove-Item $statePath -Force -ErrorAction SilentlyContinue
}
Write-Output 'restore verification finished'
