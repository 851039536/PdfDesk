param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$base = 'E:\programDevelopment\desktop\PdfDesk'
$shotDir = Join-Path $env:TEMP 'PdfDesk-verify'
New-Item -ItemType Directory -Path $shotDir -Force | Out-Null
$exe = "$base\src\PdfDesk.App\bin\$Configuration\net10.0-windows10.0.19041.0\win-x64\PdfDesk.exe"
$sample = "$base\samples\sample.pdf"
$copy = "$base\samples\sample-copy.pdf"
Copy-Item $sample $copy -Force

foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) {
    $proc.Kill()
}
Start-Sleep -Milliseconds 500

$state = Join-Path $env:LOCALAPPDATA 'PdfDesk\state.json'
if (Test-Path $state) { Remove-Item $state -Force }

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type @"
using System;
using System.Runtime.InteropServices;
public class PdfDeskUi {
    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    public static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);
    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int x, int y);
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT {
        public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public MOUSEINPUT mi; }
    public static void SendWheel(int x, int y, int delta) {
        int screenW = Math.Max(1, GetSystemMetrics(0) - 1);
        int screenH = Math.Max(1, GetSystemMetrics(1) - 1);
        var input = new INPUT { type = 0 };
        input.mi.dx = (int)((long)x * 65535 / screenW);
        input.mi.dy = (int)((long)y * 65535 / screenH);
        input.mi.mouseData = (uint)delta;
        input.mi.dwFlags = 0x0800;
        SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
    }
}
"@

function Save-WindowShot([IntPtr]$handle, [string]$name) {
    $rect = New-Object PdfDeskUi+RECT
    [PdfDeskUi]::GetWindowRect($handle, [ref]$rect) | Out-Null
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    if ($width -le 0 -or $height -le 0) { return }
    $bitmap = New-Object System.Drawing.Bitmap($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $hdc = $graphics.GetHdc()
    [PdfDeskUi]::PrintWindow($handle, $hdc, 2) | Out-Null
    $graphics.ReleaseHdc($hdc)
    $graphics.Dispose()
    $path = Join-Path $shotDir $name
    $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    Write-Output "saved $path"
}

function Find-ById([System.Windows.Automation.AutomationElement]$root, [string]$id) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Invoke-Element([System.Windows.Automation.AutomationElement]$element) {
    $pattern = $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $pattern.Invoke()
}

function Activate-Element([System.Windows.Automation.AutomationElement]$element) {
    try {
        $pattern = $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $pattern.Invoke()
        return
    } catch {
    }

    try {
        $pattern = $element.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        $pattern.Toggle()
        return
    } catch {
    }

    $pattern = $element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    $pattern.Select()
}

function Toggle-Element([System.Windows.Automation.AutomationElement]$element) {
    $pattern = $element.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $pattern.Toggle()
}

$p = Start-Process -FilePath $exe -ArgumentList $sample -PassThru
for ($i = 0; $i -lt 20 -and $p.MainWindowHandle -eq 0; $i++) {
    Start-Sleep -Milliseconds 500
    $p.Refresh()
}
$handle = [IntPtr]$p.MainWindowHandle
if ($handle -eq [IntPtr]::Zero) { throw 'main window not ready' }
[PdfDeskUi]::SetForegroundWindow($handle) | Out-Null
$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
if ($null -eq $root) { throw 'UIA root not found' }

Save-WindowShot $handle 'ui-baseline.png'

$all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.Condition]::TrueCondition)
$ids = @()
foreach ($element in $all) {
    if ($element.Current.AutomationId) { $ids += $element.Current.AutomationId }
}
Write-Output "uia elements=$($all.Count) ids=$($ids -join ',')"

$findButton = Find-ById $root 'FindButton'
Write-Output "findButton found=$($null -ne $findButton)"
if ($null -ne $findButton) {
    Activate-Element $findButton
    Start-Sleep -Milliseconds 700
}

$searchBox = Find-ById $root 'SearchBox'
Write-Output "searchBox found=$($null -ne $searchBox)"
if ($null -ne $searchBox) {
    $value = $searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $value.SetValue('search')
    Activate-Element (Find-ById $root 'SearchButton')
    Start-Sleep -Seconds 2
    Save-WindowShot $handle 'ui-search.png'
    $next = Find-ById $root 'SearchNextButton'
    Write-Output "searchNext found=$($null -ne $next)"
    if ($null -ne $next) {
        Activate-Element $next
        Start-Sleep -Milliseconds 800
        $searchStatus = Find-ById $root 'SearchStatus'
        Write-Output "search status after next=$($searchStatus.Current.Name)"
        Save-WindowShot $handle 'ui-search-next.png'
        Write-Output 'search next clicked'
    }

    # F3 keyboard accelerator via low-level keybd_event.
    [PdfDeskUi]::SetForegroundWindow($handle) | Out-Null
    Start-Sleep -Milliseconds 400
    [PdfDeskUi]::keybd_event(0x72, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 120
    [PdfDeskUi]::keybd_event(0x72, 0, 2, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 800
    $searchStatus = Find-ById $root 'SearchStatus'
    Write-Output "search status after F3=$($searchStatus.Current.Name)"
    Save-WindowShot $handle 'ui-search-f3.png'

    Write-Output 'search executed via UIA'

# Zoom preset 50%.
$zoom = Find-ById $root 'ZoomBox'
if ($null -ne $zoom) {
    $expand = $zoom.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand()
    Start-Sleep -Milliseconds 600
    $condition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)),
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, '50%')))
    $item = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -ne $item) {
        $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Seconds 1
        $status = Find-ById $root 'StatusText'
        Write-Output "status after zoom 50%= $($status.Current.Name)"
        Save-WindowShot $handle 'ui-zoom-50.png'
    } else {
        Write-Output 'zoom item 50% not found'
    }

    # Back to 100%.
    $zoom = Find-ById $root 'ZoomBox'
    $zoom.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Start-Sleep -Milliseconds 600
    $condition100 = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, '100%')
    $item100 = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants, $condition100)
    if ($null -ne $item100) {
        try {
            $item100.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        } catch {
        }
    }
    Start-Sleep -Milliseconds 600
}

# Page jump to page 2.
$pageBox = Find-ById $root 'PageBox'
if ($null -ne $pageBox) {
    $pageBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('2')
    $pageBox.SetFocus()
    Start-Sleep -Milliseconds 200
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
    Start-Sleep -Seconds 1
    $status = Find-ById $root 'StatusText'
Write-Output "status after page jump=$($status.Current.Name)"
    Save-WindowShot $handle 'ui-page2.png'
    $pageBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('1')
    $pageBox.SetFocus()
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
    Start-Sleep -Milliseconds 800
}

# Fit width / fit page via combo item indices.
function Select-ZoomByIndex([System.Windows.Automation.AutomationElement]$root, [int]$index) {
    $zoomBox = Find-ById $root 'ZoomBox'
    if ($null -eq $zoomBox) { return $false }
    $zoomBox.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Start-Sleep -Milliseconds 700
    $listCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $items = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants, $listCondition)
    Write-Output "zoom list items=$($items.Count)"
    if ($items.Count -le $index) { return $false }
    try {
        $items[$index].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        return $true
    } catch {
        Write-Output ("zoom select failed: " + $_.Exception.Message)
        return $false
    }
}

if (Select-ZoomByIndex $root 0) {
    Start-Sleep -Seconds 1
    $status = Find-ById $root 'StatusText'
    Write-Output "status after fit width=$($status.Current.Name)"
    Save-WindowShot $handle 'ui-fit-width.png'
}

if (Select-ZoomByIndex $root 1) {
    Start-Sleep -Seconds 1
    $status = Find-ById $root 'StatusText'
    Write-Output "status after fit page=$($status.Current.Name)"
    Save-WindowShot $handle 'ui-fit-page.png'
}

Select-ZoomByIndex $root 5 | Out-Null
Start-Sleep -Milliseconds 800

# Ctrl+wheel zoom in.
$rect = New-Object PdfDeskUi+RECT
[PdfDeskUi]::GetWindowRect($handle, [ref]$rect) | Out-Null
$centerX = [int](($rect.Left + $rect.Right) / 2)
$centerY = [int](($rect.Top + $rect.Bottom) / 2)
[PdfDeskUi]::SetForegroundWindow($handle) | Out-Null
Start-Sleep -Milliseconds 400
[PdfDeskUi]::SetCursorPos($centerX, $centerY) | Out-Null
Start-Sleep -Milliseconds 250
[PdfDeskUi]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 150
[PdfDeskUi]::SendWheel($centerX, $centerY, 120)
Start-Sleep -Milliseconds 300
[PdfDeskUi]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Seconds 1
$status = Find-ById $root 'StatusText'
Write-Output "status after ctrl wheel=$($status.Current.Name)"
Save-WindowShot $handle 'ui-ctrl-wheel.png'

# Ctrl+1 resets zoom to 100%.
[PdfDeskUi]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x31, 0, 0, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x31, 0, 2, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 800

# Recent files menu.
$recent = Find-ById $root 'RecentButton'
if ($null -ne $recent) {
    Activate-Element $recent
    Start-Sleep -Milliseconds 600
    $menuCondition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::MenuItem)),
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, 'sample.pdf')))
    $recentItem = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants, $menuCondition)
    Write-Output "recent sample item found=$($null -ne $recentItem)"
    if ($null -ne $recentItem) {
        Activate-Element $recentItem
        Start-Sleep -Seconds 1
        Write-Output 'recent item clicked'
    }
    [PdfDeskUi]::keybd_event(0x1B, 0, 0, [UIntPtr]::Zero)
    [PdfDeskUi]::keybd_event(0x1B, 0, 2, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 400
}

function Get-CacheMb {
    $settingsPath = Join-Path $env:LOCALAPPDATA 'PdfDesk\settings.json'
    if (-not (Test-Path $settingsPath)) { return -1 }
    $json = Get-Content $settingsPath -Raw | ConvertFrom-Json
    return [int]$json.TileCacheMegabytes
}

Write-Output "cache setting before=$((Get-CacheMb))"
[PdfDeskUi]::keybd_event(0x1B, 0, 0, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x1B, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 300
$settings = Find-ById $root 'SettingsButton'
if ($null -ne $settings) {
    Activate-Element $settings
    Start-Sleep -Milliseconds 600
    $cacheMenu = Find-ById $root 'CacheSubMenu'
    if ($null -ne $cacheMenu) {
        try {
            $cacheMenu.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        } catch {
        }
        Start-Sleep -Milliseconds 600
    }
    $cache64 = Find-ById $root 'Cache64Item'
    Write-Output "cache64 item found=$($null -ne $cache64)"
    if ($null -ne $cache64) {
        Activate-Element $cache64
        Start-Sleep -Milliseconds 800
        Write-Output "cache setting after 64=$((Get-CacheMb))"
        [PdfDeskUi]::keybd_event(0x1B, 0, 0, [UIntPtr]::Zero)
        [PdfDeskUi]::keybd_event(0x1B, 0, 2, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 300

        $settings = Find-ById $root 'SettingsButton'
        Activate-Element $settings
        Start-Sleep -Milliseconds 600
        $cacheMenu = Find-ById $root 'CacheSubMenu'
        if ($null -ne $cacheMenu) {
            try {
                $cacheMenu.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            } catch {
            }
            Start-Sleep -Milliseconds 600
        }
        $cache128 = Find-ById $root 'Cache128Item'
        if ($null -ne $cache128) {
            Activate-Element $cache128
            Start-Sleep -Milliseconds 800
            Write-Output "cache setting restored=$((Get-CacheMb))"
        }
    }
}

# Theme setting: dark then back to system.
[PdfDeskUi]::keybd_event(0x1B, 0, 0, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x1B, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 300
$settings = Find-ById $root 'SettingsButton'
if ($null -ne $settings) {
    Activate-Element $settings
    Start-Sleep -Milliseconds 600
    $themeMenu = Find-ById $root 'ThemeSubMenu'
    if ($null -ne $themeMenu) {
        try {
            $themeMenu.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        } catch {
        }
        Start-Sleep -Milliseconds 600
    }
    $darkItem = Find-ById $root 'ThemeDarkItem'
    Write-Output "theme dark item found=$($null -ne $darkItem)"
    if ($null -ne $darkItem) {
        Activate-Element $darkItem
        Start-Sleep -Seconds 1
        Save-WindowShot $handle 'ui-theme-dark.png'
        Write-Output 'dark theme applied'

        $settings = Find-ById $root 'SettingsButton'
        Activate-Element $settings
        Start-Sleep -Milliseconds 600
        $themeMenu = Find-ById $root 'ThemeSubMenu'
        if ($null -ne $themeMenu) {
            try {
                $themeMenu.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            } catch {
            }
            Start-Sleep -Milliseconds 600
        }
        $systemItem = Find-ById $root 'ThemeSystemItem'
        if ($null -ne $systemItem) {
            Activate-Element $systemItem
            Start-Sleep -Milliseconds 600
            Write-Output 'system theme restored'
        }
    }
}
} else {
    Write-Output 'search box not found via UIA'
}

$dark = Find-ById $root 'DarkToggle'
if ($null -ne $dark) {
    Activate-Element $dark
    Start-Sleep -Milliseconds 800
    Save-WindowShot $handle 'ui-dark.png'
    Activate-Element $dark
    Start-Sleep -Milliseconds 400
    Write-Output 'dark toggled twice'
}

$sidebar = Find-ById $root 'SidebarToggle'
if ($null -ne $sidebar) {
    Activate-Element $sidebar
    Start-Sleep -Seconds 2
    Save-WindowShot $handle 'ui-sidebar.png'

    $outlineTab = Find-ById $root 'OutlineTab'
    if ($null -ne $outlineTab) {
        Activate-Element $outlineTab
        Start-Sleep -Seconds 1
    }
    $outlineCondition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::TreeItem)),
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, 'Chapter One')))
    $outlineItem = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants, $outlineCondition)
    Write-Output "outline item found=$($null -ne $outlineItem)"
    if ($null -ne $outlineItem) {
        Activate-Element $outlineItem
        Start-Sleep -Seconds 1
        $status = Find-ById $root 'StatusText'
        Write-Output "status after outline click=$($status.Current.Name)"
        Save-WindowShot $handle 'ui-outline-click.png'
    }

    $thumbs = Find-ById $root 'ThumbsTab'
    if ($null -ne $thumbs) {
        Activate-Element $thumbs
        Start-Sleep -Seconds 4
        Save-WindowShot $handle 'ui-thumbnails.png'
        Write-Output 'thumbnails shown'

        $thumbList = Find-ById $root 'ThumbList'
        if ($null -ne $thumbList) {
            $thumbCondition = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::ListItem)
            $thumbItems = $thumbList.FindAll([System.Windows.Automation.TreeScope]::Children, $thumbCondition)
            Write-Output "thumbnail items=$($thumbItems.Count)"
            if ($thumbItems.Count -ge 2) {
                $thumbItems[1].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
                Start-Sleep -Seconds 2
                $status = Find-ById $root 'StatusText'
                Write-Output "status after thumbnail click=$($status.Current.Name)"
                Save-WindowShot $handle 'ui-thumb-page2.png'
                $pageBox = Find-ById $root 'PageBox'
                if ($null -ne $pageBox) {
                    $pageBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('1')
                    $pageBox.SetFocus()
                    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
                    Start-Sleep -Milliseconds 800
                }
            }
        }
    }
}

# Shortcuts: Ctrl+G focus page box, Ctrl+0 fit page, Ctrl+1 100%.
[PdfDeskUi]::SetForegroundWindow($handle) | Out-Null
Start-Sleep -Milliseconds 400
[PdfDeskUi]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x47, 0, 0, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x47, 0, 2, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 600
$pageBox = Find-ById $root 'PageBox'
Write-Output "Ctrl+G page box focused=$($pageBox.Current.HasKeyboardFocus)"

[PdfDeskUi]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x30, 0, 0, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x30, 0, 2, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 800
$status = Find-ById $root 'StatusText'
Write-Output "status after Ctrl+0=$($status.Current.Name)"

[PdfDeskUi]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x31, 0, 0, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x31, 0, 2, [UIntPtr]::Zero)
[PdfDeskUi]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 800
$status = Find-ById $root 'StatusText'
Write-Output "status after Ctrl+1=$($status.Current.Name)"

$rotate = Find-ById $root 'RotateButton'
if ($null -ne $rotate) {
    Activate-Element $rotate
    Start-Sleep -Seconds 1
    Save-WindowShot $handle 'ui-rotate.png'
    Write-Output 'rotated'
}

$p2 = Start-Process -FilePath $exe -ArgumentList $copy -PassThru
Start-Sleep -Seconds 3
$processes = @(Get-Process PdfDesk -ErrorAction SilentlyContinue)
Write-Output "pdfdesk processes after second launch: $($processes.Count)"
Save-WindowShot $handle 'ui-multitab.png'

# Ctrl+W closes the active tab.
$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$tabList = Find-ById $root 'TabListView'
$tabsBefore = if ($null -ne $tabList) {
    $tabList.FindAll([System.Windows.Automation.TreeScope]::Children,
        [System.Windows.Automation.Condition]::TrueCondition).Count
} else { -1 }
[PdfDeskUi]::SetForegroundWindow($handle) | Out-Null
Start-Sleep -Milliseconds 400
[PdfDeskUi]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskUi]::keybd_event(0x57, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskUi]::keybd_event(0x57, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[PdfDeskUi]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Seconds 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$tabList = Find-ById $root 'TabListView'
$tabsAfter = if ($null -ne $tabList) {
    $tabList.FindAll([System.Windows.Automation.TreeScope]::Children,
        [System.Windows.Automation.Condition]::TrueCondition).Count
} else { -1 }
Write-Output "tabs before Ctrl+W=$tabsBefore, after=$tabsAfter"
Save-WindowShot $handle 'ui-ctrl-w.png'

foreach ($proc in $processes) {
    $proc.CloseMainWindow() | Out-Null
}
Start-Sleep -Seconds 2
foreach ($proc in @(Get-Process PdfDesk -ErrorAction SilentlyContinue)) {
    $proc.Kill()
}

Remove-Item $copy -Force -ErrorAction SilentlyContinue
Write-Output 'ui verification finished'
