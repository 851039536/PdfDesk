param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [string]$ExePath = ''
)

$ErrorActionPreference = 'Stop'

# Shared Win32/UIA/screenshot helpers.
. (Join-Path $PSScriptRoot 'verify-common.ps1')
$base = Split-Path -Parent $PSScriptRoot
$exe = if ($ExePath) { $ExePath } else { "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe" }
$sample = "$base\samples\sample.pdf"

$settingsPath = Join-Path $env:LOCALAPPDATA 'PdfDesk\settings.json'
$settingsBackup = Join-Path $env:TEMP 'pdfdesk-settings-backup.json'
$stubDir = Join-Path $env:TEMP 'pdfdesk-translate-stub'
$port = 18765

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
Start-Sleep -Milliseconds 500

# Recover from a previous crashed run first: its stub settings may still be live in settings.json.
if (Test-Path $settingsBackup) {
    if (Test-Path $settingsPath) { Copy-Item $settingsBackup $settingsPath -Force }
    Remove-Item $settingsBackup -Force
}
if (Test-Path $settingsPath) { Copy-Item $settingsPath $settingsBackup -Force }
Remove-Item $stubDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $stubDir -Force | Out-Null

# Minimal HTTP stub on 127.0.0.1 (TcpListener avoids the HTTP.sys URL ACL requirement).
$job = Start-Job -ScriptBlock {
    param($port, $dir)

    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $port)
    $listener.Start()
    $json = '{"choices":[{"message":{"role":"assistant","content":"STUB-TRANSLATION"},"finish_reason":"stop"}],"usage":{"prompt_tokens":10,"completion_tokens":3,"total_tokens":13}}'
    $responseBody = [System.Text.Encoding]::UTF8.GetBytes($json)

    while ($true) {
        $client = $listener.AcceptTcpClient()
        try {
            $stream = $client.GetStream()
            $buffer = New-Object byte[] 8192
            $received = 0
            $headerEnd = -1
            while ($headerEnd -lt 0) {
                $read = $stream.Read($buffer, $received, $buffer.Length - $received)
                if ($read -le 0) { break }
                $received += $read
                $text = [System.Text.Encoding]::ASCII.GetString($buffer, 0, $received)
                $headerEnd = $text.IndexOf("`r`n`r`n")
            }

            $text = [System.Text.Encoding]::ASCII.GetString($buffer, 0, [Math]::Max(0, $received))
            $contentLength = 0
            if ($text -match '(?im)^Content-Length:\s*(\d+)') { $contentLength = [int]$Matches[1] }
            $bodyStart = if ($headerEnd -ge 0) { $headerEnd + 4 } else { 0 }
            $bodyText = ''
            if ($contentLength -gt 0) {
                $bodyBytes = New-Object byte[] $contentLength
                $have = $received - $bodyStart
                if ($have -gt 0) { [Array]::Copy($buffer, $bodyStart, $bodyBytes, 0, [Math]::Min($have, $contentLength)) }
                $offset = [Math]::Min($have, $contentLength)
                while ($offset -lt $contentLength) {
                    $read = $stream.Read($bodyBytes, $offset, $contentLength - $offset)
                    if ($read -le 0) { break }
                    $offset += $read
                }
                $bodyText = [System.Text.Encoding]::UTF8.GetString($bodyBytes)
            }

            $countFile = Join-Path $dir 'count.txt'
            $count = 0
            if (Test-Path $countFile) { $count = [int](Get-Content $countFile -Raw) }
            $count++
            Set-Content -Path $countFile -Value $count -NoNewline
            Set-Content -Path (Join-Path $dir 'last.json') -Value $bodyText

            $head = "HTTP/1.1 200 OK`r`nContent-Type: application/json; charset=utf-8`r`nContent-Length: $($responseBody.Length)`r`nConnection: close`r`n`r`n"
            $headBytes = [System.Text.Encoding]::ASCII.GetBytes($head)
            $stream.Write($headBytes, 0, $headBytes.Length)
            $stream.Write($responseBody, 0, $responseBody.Length)
            $stream.Flush()
        }
        finally {
            $client.Close()
        }
    }
} -ArgumentList $port, $stubDir

Start-Sleep -Seconds 1

# Merge translation settings into the existing settings file (keep unrelated fields).
$settings = @{}
if (Test-Path $settingsBackup) {
    try {
        $existing = Get-Content $settingsBackup -Raw | ConvertFrom-Json -AsHashtable
        if ($existing) { $settings = $existing }
    } catch {
        $settings = @{}
    }
}
$settings['TranslateBaseUrl'] = "http://127.0.0.1:$port/v1"
$settings['TranslateConsentGiven'] = $true
$settings['TranslateModel'] = 'stub'
$settings['TranslateTargetLanguage'] = 'English'
$settings['PreferOfflineTranslation'] = $false
$settings | ConvertTo-Json -Depth 6 | Set-Content -Path $settingsPath -Encoding UTF8

$startup = Join-Path $env:LOCALAPPDATA 'PdfDesk\startup.log'
Remove-Item $startup -Force -ErrorAction SilentlyContinue

# The user's settings must be restored even when an assertion throws; otherwise the stub
# endpoint/target language stays behind and later real translations look "broken".
$p = $null
try {

$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$handle = [IntPtr]$p.MainWindowHandle
if ($handle -eq [IntPtr]::Zero) { throw 'main window not ready' }
Force-Foreground $handle
Start-Sleep -Seconds 3

function Send-TranslateShortcut {
    [PdfDeskWin32]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)   # Ctrl down
    Start-Sleep -Milliseconds 80
    [PdfDeskWin32]::keybd_event(0x10, 0, 0, [UIntPtr]::Zero)   # Shift down
    Start-Sleep -Milliseconds 80
    [PdfDeskWin32]::keybd_event(0x54, 0, 0, [UIntPtr]::Zero)   # T down
    Start-Sleep -Milliseconds 80
    [PdfDeskWin32]::keybd_event(0x54, 0, 2, [UIntPtr]::Zero)   # T up
    Start-Sleep -Milliseconds 80
    [PdfDeskWin32]::keybd_event(0x10, 0, 2, [UIntPtr]::Zero)   # Shift up
    Start-Sleep -Milliseconds 80
    [PdfDeskWin32]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)   # Ctrl up
}

function Invoke-TranslateButton {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'TranslateButton')
    $button = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -eq $button) { throw 'TranslateButton not found' }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Read-ElementName([string]$automationId) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
    $element = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -eq $element) { return '' }
    return $element.Current.Name
}

function Read-Count {
    $countFile = Join-Path $stubDir 'count.txt'
    if (Test-Path $countFile) { return [int](Get-Content $countFile -Raw) }
    return 0
}

Invoke-TranslateButton
Start-Sleep -Seconds 3

$translated = Read-ElementName 'TranslationText'
$status = Read-ElementName 'TranslationStatus'
$countAfterFirst = Read-Count
Write-Output "first translation text=[$translated]"
Write-Output "first translation status=[$status]"
Write-Output "stub requests after first=$countAfterFirst"

Invoke-TranslateButton
Start-Sleep -Seconds 2
$countAfterSecond = Read-Count
Write-Output "stub requests after second=$countAfterSecond (cache hit expected: unchanged)"

if ($translated -notmatch 'STUB-TRANSLATION') { throw "translation pane did not show stub result: [$translated]" }
if ($countAfterFirst -lt 1) { throw 'stub received no request' }
if ($countAfterSecond -ne $countAfterFirst) { throw "cache miss: stub requests $countAfterFirst -> $countAfterSecond" }

if (Test-Path $startup) {
    Get-Content $startup -Tail 20 | Where-Object { $_ -match 'translate|Translation' } | ForEach-Object { Write-Output "log: $_" }
}

Write-Output 'translate verify finished'

}
finally {
    if ($null -ne $p -and -not $p.HasExited) {
        $p.CloseMainWindow() | Out-Null
        Start-Sleep -Seconds 2
    }
    foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) { $proc.Kill() }
    Stop-Job $job -ErrorAction SilentlyContinue
    Remove-Job $job -Force -ErrorAction SilentlyContinue
    if (Test-Path $settingsBackup) {
        Copy-Item $settingsBackup $settingsPath -Force
        Remove-Item $settingsBackup -Force
    }
}
