param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [string]$ExePath = '',
    [string]$SamplePath = '',
    [switch]$ScreenCapture
)

$exe = if ($ExePath) {
    $ExePath
} else {
    "E:\programDevelopment\desktop\PdfDesk\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
}
$sample = if ($SamplePath) {
    $SamplePath
} else {
    'E:\programDevelopment\desktop\PdfDesk\samples\sample.pdf'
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

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class PdfDeskCapture {
    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hwnd);
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
}
"@

if ($alive) {
    $p.Refresh()
    $handle = $p.MainWindowHandle
    Write-Output "hwnd=$handle"
    if ($handle -ne 0) {
        $rect = New-Object PdfDeskCapture+RECT
        [PdfDeskCapture]::GetWindowRect($handle, [ref]$rect) | Out-Null
        $width = $rect.Right - $rect.Left
        $height = $rect.Bottom - $rect.Top
        if ($width -gt 0 -and $height -gt 0) {
            $bitmap = New-Object System.Drawing.Bitmap($width, $height)
            $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
            if ($ScreenCapture) {
                [PdfDeskCapture]::SetForegroundWindow($handle) | Out-Null
                Start-Sleep -Milliseconds 500
                $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, $bitmap.Size)
            } else {
                $hdc = $graphics.GetHdc()
                [PdfDeskCapture]::PrintWindow($handle, $hdc, 2) | Out-Null
                $graphics.ReleaseHdc($hdc)
            }
            $graphics.Dispose()
            # Screenshots go to %TEMP% only, never into the repo (see AGENTS.md).
            $shotDir = Join-Path $env:TEMP 'PdfDesk-verify'
            New-Item -ItemType Directory -Path $shotDir -Force | Out-Null
            $shot = Join-Path $shotDir 'window.png'
            $bitmap.Save($shot, [System.Drawing.Imaging.ImageFormat]::Png)
            $bitmap.Dispose()
            Write-Output "screenshot=$shot"
        }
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
