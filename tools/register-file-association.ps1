param(
    [string]$ExePath = '',
    [switch]$Unregister,
    [switch]$MakeDefault
)

$ErrorActionPreference = 'Stop'
$progId = 'PdfDesk.pdf'
$appFile = 'PdfDesk.exe'

function Find-Exe {
    if ($ExePath) {
        if (-not (Test-Path -LiteralPath $ExePath)) { throw "PdfDesk.exe not found: $ExePath" }
        return (Resolve-Path -LiteralPath $ExePath).Path
    }

    $root = Split-Path -Parent $PSScriptRoot
    $candidates = @(
        (Join-Path $PSScriptRoot 'PdfDesk.exe'),
        (Join-Path $root 'dist\PdfDesk-win-x64\Release\PdfDesk.exe'),
        (Join-Path $root 'src\PdfDesk.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe'),
        (Join-Path $root 'src\PdfDesk.App\bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe'),
        (Join-Path $root 'src\PdfDesk.App\bin\Release\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe'),
        (Join-Path $root 'src\PdfDesk.App\bin\Debug\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe')
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) { return (Resolve-Path -LiteralPath $candidate).Path }
    }
    throw 'PdfDesk.exe not found. Pass -ExePath "D:\path\PdfDesk.exe".'
}

function Set-String([string]$key, [string]$name, [string]$value) {
    New-Item -Path $key -Force | Out-Null
    if ($name -eq '') {
        Set-Item -Path $key -Value $value
    }
    else {
        New-ItemProperty -Path $key -Name $name -Value $value -PropertyType String -Force | Out-Null
    }
}

function Remove-KeySafe([string]$key) {
    if (Test-Path $key) { Remove-Item -Path $key -Recurse -Force }
}

Add-Type -Namespace PdfDeskShell -Name NativeMethods -MemberDefinition @'
[DllImport("shell32.dll")]
public static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
'@

function Notify-Shell {
    [PdfDeskShell.NativeMethods]::SHChangeNotify(0x08000000, 0x1000, [IntPtr]::Zero, [IntPtr]::Zero)
}

if ($Unregister) {
    Remove-KeySafe "HKCU:\Software\Classes\$progId"
    Remove-KeySafe "HKCU:\Software\Classes\Applications\$appFile"
    Remove-ItemProperty -Path 'HKCU:\Software\Classes\.pdf\OpenWithProgids' -Name $progId -ErrorAction SilentlyContinue
    Remove-KeySafe 'HKCU:\Software\PdfDesk\Capabilities'
    Remove-ItemProperty -Path 'HKCU:\Software\RegisteredApplications' -Name 'PdfDesk' -ErrorAction SilentlyContinue
    Notify-Shell
    Write-Output "Unregistered PdfDesk PDF association."
    exit 0
}

$exe = Find-Exe
$command = '"' + $exe + '" "%1"'

Set-String "HKCU:\Software\Classes\$progId" '' 'PDF Document'
Set-String "HKCU:\Software\Classes\$progId" 'FriendlyTypeName' 'PDF Document'
Set-String "HKCU:\Software\Classes\$progId\DefaultIcon" '' "$exe,0"
Set-String "HKCU:\Software\Classes\$progId\shell\open\command" '' $command

Set-String "HKCU:\Software\Classes\Applications\$appFile" 'FriendlyAppName' 'PdfDesk'
Set-String "HKCU:\Software\Classes\Applications\$appFile" 'ApplicationName' 'PdfDesk'
Set-String "HKCU:\Software\Classes\Applications\$appFile\DefaultIcon" '' "$exe,0"
Set-String "HKCU:\Software\Classes\Applications\$appFile\shell\open\command" '' $command
Set-String "HKCU:\Software\Classes\Applications\$appFile\SupportedTypes" '.pdf' ''

New-Item -Path 'HKCU:\Software\Classes\.pdf\OpenWithProgids' -Force | Out-Null
New-ItemProperty -Path 'HKCU:\Software\Classes\.pdf\OpenWithProgids' -Name $progId -Value '' -PropertyType String -Force | Out-Null

Set-String 'HKCU:\Software\PdfDesk\Capabilities' 'ApplicationName' 'PdfDesk'
Set-String 'HKCU:\Software\PdfDesk\Capabilities' 'ApplicationDescription' 'High-performance PDF reader'
Set-String 'HKCU:\Software\PdfDesk\Capabilities\FileAssociations' '.pdf' $progId
Set-String 'HKCU:\Software\RegisteredApplications' 'PdfDesk' 'Software\PdfDesk\Capabilities'

if ($MakeDefault) {
    Set-String 'HKCU:\Software\Classes\.pdf' '' $progId
}

Notify-Shell
Write-Output "Registered: $exe"
Write-Output "PDF -> right click -> Open with -> Choose another app -> PdfDesk -> Always use."
if ($MakeDefault) {
    Write-Output "Also wrote HKCU .pdf default. If Windows keeps the old app, pick PdfDesk in Settings > Apps > Default apps."
    Start-Process 'ms-settings:defaultapps'
}
