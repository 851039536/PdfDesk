param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [string]$ExePath = '',
    [string]$SamplePath = '',
    [switch]$ScreenCapture
)

$base = Split-Path -Parent $PSScriptRoot

# 共用 P/Invoke 与截图设施（截图只写 %TEMP%\PdfDesk-verify）。
. (Join-Path $PSScriptRoot 'verify-common.ps1')

$exe = if ($ExePath) {
    $ExePath
} else {
    "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
}
$sample = if ($SamplePath) {
    $SamplePath
} else {
    "$base\samples\sample.pdf"
}
$crash = Join-Path $env:LOCALAPPDATA 'PdfDesk\crash.log'
$startup = Join-Path $env:LOCALAPPDATA 'PdfDesk\startup.log'

foreach ($log in @($crash, $startup)) {
    if (Test-Path $log) { Remove-Item $log -Force }
}

$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
Start-Sleep -Seconds 8

$alive = -not $p.HasExited
Write-Output "alive=$alive"
Get-Process -Id $p.Id -ErrorAction SilentlyContinue |
    Select-Object Id, ProcessName, MainWindowTitle, @{n='PrivateMB';e={[int]($_.PrivateMemorySize64/1MB)}} |
    Format-List

if (Test-Path $startup) {
    Write-Output '--- startup.log ---'
    Get-Content $startup -Tail 60
}

if ($alive) {
    $p.Refresh()
    $handle = $p.MainWindowHandle
    Write-Output "hwnd=$handle"
    if ($handle -ne 0) {
        $shot = Join-Path (Get-VerifyShotDir) 'window.png'
        Save-Shot -handle $handle -name 'window.png' -FromScreen:$ScreenCapture
        Write-Output "screenshot=$shot"
    }
}

if (Test-Path $crash) {
    Write-Output '--- crash.log ---'
    Get-Content $crash -Tail 40
} else {
    Write-Output 'no crash.log'
}

if ($alive) {
    $p.CloseMainWindow() | Out-Null
    Start-Sleep -Seconds 3
    if (-not $p.HasExited) { $p.Kill() }
    Write-Output 'closed'
}
