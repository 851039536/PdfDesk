param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [double]$Zoom = 1.0,
    [int]$Rotation = 0,
    [int]$PageIndex = 1,
    [string]$OutName = 'ui-restore-page2.png'
)

$ErrorActionPreference = 'Stop'
$base = 'E:\programDevelopment\desktop\PdfDesk'
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$sample = "$base\samples\sample.pdf"

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500

$dir = Join-Path $env:LOCALAPPDATA 'PdfDesk'
New-Item -ItemType Directory -Path $dir -Force | Out-Null
$statePath = Join-Path $dir 'state.json'
$fullPath = (Resolve-Path $sample).Path
$state = [ordered]@{
    RecentFiles = @($fullPath)
    Positions = [ordered]@{
        $fullPath = [ordered]@{ Zoom = $Zoom; PageIndex = $PageIndex; ScrollOffset = 0.0; Rotation = $Rotation }
    }
}
$state | ConvertTo-Json -Depth 5 | Set-Content -Path $statePath -Encoding UTF8
Write-Output "seeded $statePath"

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class PdfDeskRestore {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
}
"@

$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$handle = [IntPtr]$p.MainWindowHandle
Start-Sleep -Seconds 3

$rect = New-Object PdfDeskRestore+RECT
[PdfDeskRestore]::GetWindowRect($handle, [ref]$rect) | Out-Null
$width = $rect.Right - $rect.Left
$height = $rect.Bottom - $rect.Top
$bitmap = New-Object System.Drawing.Bitmap($width, $height)
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
$hdc = $graphics.GetHdc()
[PdfDeskRestore]::PrintWindow($handle, $hdc, 2) | Out-Null
$graphics.ReleaseHdc($hdc)
$graphics.Dispose()
$shot = Join-Path "$base\samples" $OutName
$bitmap.Save($shot, [System.Drawing.Imaging.ImageFormat]::Png)
$bitmap.Dispose()
Write-Output "saved $shot"

$p.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Write-Output 'restore verification finished'
