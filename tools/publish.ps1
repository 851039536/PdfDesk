param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
# Compress-Archive 的进度条会刷满控制台，且打包 100 MB 时明显拖慢输出。
$ProgressPreference = 'SilentlyContinue'
$base = Split-Path -Parent $PSScriptRoot
$output = Join-Path $base "dist\PdfDesk-win-x64\$Configuration"
$zip = Join-Path $base "dist\PdfDesk-win-x64-$Configuration.zip"

if (Test-Path $output) { Remove-Item $output -Recurse -Force }

dotnet publish (Join-Path $base 'src\PdfDesk.App\PdfDesk.App.csproj') `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -o $output
if ($LASTEXITCODE -ne 0) { throw "publish failed with $LASTEXITCODE" }

# WinUI 3 unpackaged publish can omit compiled XAML artifacts; copy them from the
# working build output so the app can load App.xaml/UserControls at runtime.
$buildDir = Join-Path $base "src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64"
Copy-Item (Join-Path $buildDir '*.xbf') $output -Force
foreach ($folder in @('Controls', 'Views')) {
    $source = Join-Path $buildDir $folder
    if (Test-Path $source) {
        Copy-Item $source (Join-Path $output $folder) -Recurse -Force
    }
}
Copy-Item (Join-Path $buildDir 'PdfDesk.pri') $output -Force

# Optional helper: register PdfDesk in the PDF "Open with" list for the current user.
Copy-Item (Join-Path $base 'tools\register-file-association.ps1') $output -Force
Copy-Item (Join-Path $base 'tools\register-file-association.bat') $output -Force

# Windows App SDK drags in DirectML, which PdfDesk never uses. Drop only that file.
# onnxruntime.dll is now a real dependency (offline OPUS-MT translation): the Windows App SDK
# may also ship a copy, so overwrite it with the exact Microsoft.ML.OnnxRuntime 1.32.0 native
# engine and fail the build when that file is missing (a package that "starts but translates
# with a missing entry point" is worse than a failed publish).
$directMl = Join-Path $output 'DirectML.dll'
if (Test-Path $directMl) { Remove-Item $directMl -Force }

$nugetRoot = ((& dotnet nuget locals global-packages --list) | Out-String)
$nugetRoot = ($nugetRoot -replace '(?m)^global-packages:\s*', '').Trim()
$onnxSource = Join-Path $nugetRoot 'microsoft.ml.onnxruntime\1.32.0\runtimes\win-x64\native\onnxruntime.dll'
if (-not (Test-Path $onnxSource)) {
    throw "onnxruntime.dll not found at $onnxSource. Run restore or check the NuGet global packages folder."
}

Copy-Item $onnxSource (Join-Path $output 'onnxruntime.dll') -Force
foreach ($required in @('onnxruntime.dll', 'PdfDesk.Ml.dll', 'Sdcb.SimdPaddleOCR.dll',
                        'Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny.dll')) {
    $path = Join-Path $output $required
    if (-not (Test-Path $path)) { throw "publish output is missing $required (OCR/offline translation would fail)." }
}

# Packaged readme. The text lives in a separate UTF-8 file on purpose: Windows PowerShell
# 5.1 parses .ps1 as ANSI, so Chinese literals inside this script would be garbled.
Copy-Item (Join-Path $base 'tools\package-readme.txt') (Join-Path $output 'README.txt') -Force

if (Test-Path $zip) { Remove-Item $zip -Force }

# ZipFile.CreateFromDirectory instead of Compress-Archive: the cmdlet draws a progress bar
# on the console that stream redirection cannot capture, which floods package.ps1's output.
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory(
    $output,
    $zip,
    [IO.Compression.CompressionLevel]::Optimal,
    $false)

Write-Output "published: $output"
Write-Output "zip: $zip ($([int]((Get-Item $zip).Length / 1MB)) MB)"
