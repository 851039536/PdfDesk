param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$base = 'E:\programDevelopment\desktop\PdfDesk'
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

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zip -CompressionLevel Optimal
Write-Output "published: $output"
Write-Output "zip: $zip ($([int]((Get-Item $zip).Length / 1MB)) MB)"
