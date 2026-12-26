# ExplorerBridge.ps1
# ExplorerABC's Explorer automation helper (Windows PowerShell 5.1, built-in only).
#
# Why a PowerShell helper instead of doing this in the .NET 8 app:
#   * On some machines (including the one this tool was developed on) the DCOM
#     launch permission for ShellWindows is denied to ordinary .NET processes
#     (E_ACCESSDENIED), while the interactive Windows PowerShell 5.1 shell is
#     allowed to activate it.  Shell.Application is how we learn which folder a
#     tab shows and which tabs a window has.
#   * The raw UIA COM interop package returned an empty tree from a .NET 8
#     console here, while the System.Windows.Automation managed client in
#     Windows PowerShell 5.1 reads the real Explorer tree.  UIA is how we read
#     the active tab, the real file-list geometry, the visible rows and the
#     scroll position, and how we scroll without touching the selection.
#   Both are therefore done in this long-lived helper.  The WPF app owns the
#   overlay, positioning, indexing and input; this process only reads state,
#   issues ScrollPattern.SetScrollPercent and — when the app asks it to normalize
#   the view to Name ascending — invokes the first column header (or, if that
#   header has no InvokePattern and Explorer is foreground, clicks its centre).
#   It never selects, focuses or invokes a list item and never writes to disk.
#
# Protocol: one JSON object per line over stdin/stdout, UTF-8, stdout is protocol
# only, diagnostics go to stderr.
#
#   -> {"id":1,"cmd":"ping"}
#   <- {"id":1,"ok":true,"pong":true,"pid":1234}
#
#   -> {"id":2,"cmd":"state","hwnd":203074}
#   <- {"id":2,"ok":true,"hwnd":203074,"tab":0,"tabCount":1,"tabNames":["ExampleFolder"],
#       "path":"C:\\...\\ExampleFolder","name":"ExampleFolder","isFs":true,
#       "comItems":[{"n":"AlphaFolder","f":true},{"n":"apple-01.txt","f":false},...],
#       "viewMode":4,"details":true,
#       "columns":[{"name":"名称","aid":"System.ItemNameDisplay","status":"已排序(升序)"},...],
#       "sortColumn":"System.ItemNameDisplay","sortStatus":"已排序(升序)","sortDir":"asc",
#       "list":{"x":..,"y":..,"w":..,"h":..},"header":{"x":..,"y":..,"w":..,"h":..},
#       "rows":[{"n":"AlphaFolder","x":..,"y":..,"w":..,"h":..},...],
#       "scroll":{"pct":0,"view":25.2,"scrollable":true},
#       "selection":["notes.txt"],"pane":"ExampleFolder"}
#   comItems = a content snapshot of the folder: filesystem names + directory flags, used to
#   detect add/delete/rename changes and to map names to folder/file; it can include items the
#   view hides. The display order is NOT taken from here (see viewNames). Reading it from the
#   filesystem instead of per-item COM keeps 5000-item folders fast (~0.2 s vs ~9 s).
#   viewMode = Shell Document.CurrentViewMode (4 = Details, 6 = Tiles, 8 = Content,
#   1 = icons, 2 = small icons, 3 = List); details = Details with column headers;
#   columns = UIColumnHeader children of the active list scoped to that list only;
#   sortColumn/sortStatus = the one header carrying a non-empty ItemStatus
#   ("已排序(升序)"/"已排序(降序)"); sortDir = "asc"/"desc" derived from it.
#   The app only shows its index when details is true AND sortColumn is the Name
#   column (either direction).  This bridge never changes the view or the sort.
#
#   -> {"id":3,"cmd":"view","hwnd":203074}
#   <- {"id":3,"ok":true,"viewNames":["AlphaFolder","BetaFolder","#hashtag.txt",...],"fallback":false}
#   viewNames = the ACTUAL virtualized list order (UIA ItemContainerPattern),
#   including exactly the items the current view shows.  Requested only on attach
#   and when comItems changes, so polling stays cheap.
#
#   -> {"id":4,"cmd":"scroll","hwnd":203074,"pct":42.5}
#   <- {"id":4,"ok":true,"pct":42.5,"selection":["apple-notes.md"]}
#   Only ScrollPattern.SetScrollPercent is used: no selection / focus changes.
#
#   -> {"id":5,"cmd":"diag"} / {"id":6,"cmd":"quit"}
#   There is deliberately no "sort by name" command: since 1.4.0 the app never
#   touches Explorer's sort, it only reads it and hides when the sort/view is
#   not supported.

$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }
try { [Console]::InputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

# UIA rectangles are virtualized for DPI-unaware callers.  Windows PowerShell 5.1
# starts DPI-unaware, so on a 125/150/200% monitor it would report virtualized
# coordinates that do not match the PerMonitorV2 WPF host's physical pixels.
# Switch this helper to Per-Monitor-V2 before any UIA call; fall back to the
# older per-monitor API and (last) a per-thread context switch.
try {
    Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class ExplorerABC_DpiContext {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);
    [DllImport("shcore.dll")] public static extern int SetProcessDpiAwareness(int value);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);
}
"@
    $dpiOk = $false
    try { $dpiOk = [ExplorerABC_DpiContext]::SetProcessDpiAwarenessContext([IntPtr](-4)) } catch { }
    if (-not $dpiOk) { try { [void][ExplorerABC_DpiContext]::SetProcessDpiAwareness(2) } catch { } }
    try { [void][ExplorerABC_DpiContext]::SetThreadDpiAwarenessContext([IntPtr](-4)) } catch { }
    [Console]::Error.WriteLine("dpi-awareness: pmv2=$dpiOk")
} catch {
    [Console]::Error.WriteLine("dpi-awareness setup failed: $($_.Exception.Message)")
}

try {
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
} catch {
    [Console]::Error.WriteLine("UIA assemblies unavailable: $($_.Exception.Message)")
    exit 2
}

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]
$IC = [System.Windows.Automation.ItemContainerPattern]
$SP = [System.Windows.Automation.ScrollPattern]
$SELP = [System.Windows.Automation.SelectionPattern]
$SIP = [System.Windows.Automation.SelectionItemPattern]

function Write-Reply([hashtable]$payload) {
    $json = $payload | ConvertTo-Json -Compress -Depth 8
    [Console]::Out.WriteLine($json)
    [Console]::Out.Flush()
}

# One Shell.Application instance is reused for the helper's lifetime. A stale COM
# wrapper (after Explorer restarts or a tab closes) can throw on Windows(); reset it
# and retry once instead of failing the whole request.
$script:ShellApp = $null
function Get-Shell {
    if ($null -eq $script:ShellApp) {
        $script:ShellApp = New-Object -ComObject Shell.Application
    }
    return $script:ShellApp
}

function Get-UrlPath([string]$loc) {
    if ([string]::IsNullOrEmpty($loc)) { return $null }
    if ($loc -notmatch '^file://') { return $null }
    try { return ([Uri]$loc).LocalPath } catch { return $null }
}

function Test-RealFolder($item) {
    # IsFolder is also true for archives (.zip); only real filesystem folders count as folders.
    # IsFileSystem is the cheapest reliable discriminator; the Test-Path check also excludes
    # libraries / search results / shell-namespace items that are not on disk.
    try {
        if (-not $item.IsFolder) { return $false }
        try { if (-not [bool]$item.IsFileSystem) { return $false } } catch { }
        $p = [string]$item.Path
        if ([string]::IsNullOrEmpty($p)) { return $false }
        return (Test-Path -LiteralPath $p -PathType Container)
    } catch { return $false }
}

function Get-WindowEntries($shell, [long]$hwnd) {
    $all = @()
    try { $all = @($shell.Windows()) } catch {
        # A stale Shell.Application wrapper: drop it so the next call creates a fresh one.
        $script:ShellApp = $null
        $all = @()
    }
    $mine = @()
    foreach ($w in $all) {
        try { if ([long]$w.HWND -eq $hwnd) { $mine += $w } } catch { }
    }
    return $mine
}

# Maps the UIA selected tab (index within the tab strip + name) onto the ShellWindows
# entries for this HWND (one entry per tab, in tab-strip order). Duplicate tab names
# (two tabs showing 主文件夹) are resolved by index first, then by a unique name match.
function Resolve-ActiveEntryIndex($view, $info, [int]$count) {
    if ($count -le 0) { return 0 }
    if ($null -eq $view) { return 0 }
    $selIdx = 0; try { $selIdx = [int]$view.selIdx } catch { $selIdx = -1 }
    $selName = ''; try { $selName = [string]$view.selName } catch { }
    if ($selIdx -ge 0 -and $selIdx -lt $count) {
        if ($selName -eq '' -or $info[$selIdx].name -eq $selName) { return $selIdx }
        if ($selName -ne '') {
            for ($i = 0; $i -lt $count; $i++) { if ($info[$i].name -eq $selName) { return $i } }
        }
        return $selIdx
    }
    if ($selName -ne '') {
        for ($i = 0; $i -lt $count; $i++) { if ($info[$i].name -eq $selName) { return $i } }
    }
    return 0
}

function Get-EntryInfo($w) {
    $loc = ''; $name = ''
    try { $loc = [string]$w.LocationURL } catch { }
    try { $name = [string]$w.LocationName } catch { }
    return @{ loc = $loc; name = $name }
}

function Get-Rect($el) {
    $r = $el.Current.BoundingRectangle
    if ($r.IsEmpty) { return $null }
    return @{ x = [int][math]::Round($r.Left); y = [int][math]::Round($r.Top); w = [int][math]::Round($r.Width); h = [int][math]::Round($r.Height) }
}

function Find-AllType($root, $type) {
    return $root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $type)))
}

function Find-AllClass($root, [string]$cls) {
    return $root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ClassNameProperty, $cls)))
}

function Get-RuntimeId($el) {
    try {
        $ids = @($el.GetRuntimeId())
        if ($ids.Count -eq 0) { return '' }
        return (($ids | ForEach-Object { [string]$_ }) -join '.')
    } catch { return '' }
}

function Get-ContainingPane($win, $el) {
    $cur = $el
    for ($i = 0; $i -lt 16 -and $null -ne $cur; $i++) {
        try { if ([string]$cur.Current.ClassName -eq 'ShellTabWindowClass') { return $cur } } catch { }
        try { $cur = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($cur) } catch { $cur = $null }
    }
    return $null
}

# Reads the tab strip and finds the pane/file list that belongs to the ACTIVE tab.
#
# A Windows 11 Explorer window can host several tabs; each tab has its own
# ShellTabWindowClass pane and only the active pane is visible.  Two traps this
# function avoids:
#   * The left navigation rail exposes TabItems too (收藏夹 / 已共享 ...), so the
#     tab strip must be scoped to the TabView's TabListView; counting every TabItem
#     makes the selected index point at the wrong ShellWindows entry and makes a
#     virtual root (Home) look like the previously active folder tab.
#   * Tab names are not unique (several tabs can be 主文件夹), so the active pane
#     is chosen by hit-testing the middle of the window and walking up to its
#     ShellTabWindowClass; name matching is only a fallback for when the hit-test
#     fails.  The old "non-offscreen pane with a list" fallback could pick a hidden
#     folder tab's list while Home was active.
function Get-ActiveView($win) {
    $tabItems = @(); $tabNamesUia = @(); $selIdx = -1; $selName = ''
    try {
        $strip = @()
        try {
            $tv = @($win.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, 'TabView'))))
            if ($tv.Count -gt 0) {
                $lists = @($tv[0].FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ClassNameProperty, 'TabListView'))))
                if ($lists.Count -gt 0) { $strip = @(Find-AllType $lists[0] $CT::TabItem) }
            }
        } catch { }
        if ($strip.Count -eq 0) {
            # Template fallback: keep only TabItems under a TabListView ancestor and
            # never one under the navigation host.
            $kept = @()
            try {
                foreach ($t in @(Find-AllType $win $CT::TabItem)) {
                    $p = $t; $isTab = $false; $isNav = $false
                    for ($k = 0; $k -lt 6 -and $null -ne $p; $k++) {
                        $aid = ''; try { $aid = [string]$p.Current.AutomationId } catch { }
                        if ($aid -eq 'TabListView') { $isTab = $true; break }
                        if ($aid -eq 'TopNavMenuItemsHost' -or $aid -eq 'NavigationView') { $isNav = $true; break }
                        try { $p = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($p) } catch { $p = $null }
                    }
                    if ($isTab -and -not $isNav) { $kept += $t }
                }
            } catch { }
            $strip = $kept
        }
        $tabItems = $strip
        for ($i = 0; $i -lt $tabItems.Count; $i++) {
            $t = $tabItems[$i]
            $n = ''; try { $n = [string]$t.Current.Name } catch { }
            $tabNamesUia += $n
            $sel = $false
            try { $sel = [bool]$t.GetCurrentPattern($SIP::Pattern).Current.IsSelected } catch { }
            if ($sel) { $selIdx = $i; $selName = $n }
        }
    } catch { }

    # Collect every pane (active or not), with its list if it currently has one.
    $allPanes = @()
    try {
        foreach ($p in @(Find-AllClass $win 'ShellTabWindowClass')) {
            $pn = ''; try { $pn = [string]$p.Current.Name } catch { }
            $lists = @(); try { $lists = @(Find-AllClass $p 'UIItemsView') } catch { }
            $l = $null; if ($lists.Count -gt 0) { $l = $lists[0] }
            $allPanes += @{ pane = $p; name = $pn; list = $l; rid = (Get-RuntimeId $p) }
        }
    } catch { }

    # 1) Hit-test the middle/lower-middle of the window: whatever pane is visible there is
    #    the active one.  This is independent of pane order and of duplicate tab names.
    $picked = $null
    try {
        $wr = $win.Current.BoundingRectangle
        if (-not $wr.IsEmpty -and $wr.Width -gt 20 -and $wr.Height -gt 20) {
            $hit = $AE::FromPoint([System.Windows.Point]::new($wr.Left + $wr.Width / 2.0, $wr.Top + $wr.Height * 0.6))
            $hp = Get-ContainingPane $win $hit
            if ($null -ne $hp) {
                $hrid = Get-RuntimeId $hp
                foreach ($c in $allPanes) { if ($c.rid -ne '' -and $c.rid -eq $hrid) { $picked = $c; break } }
                if ($null -eq $picked) {
                    $hn = ''; try { $hn = [string]$hp.Current.Name } catch { }
                    foreach ($c in $allPanes) { if ($c.name -eq $hn) { $picked = $c; break } }
                }
            }
        }
    } catch { }

    # 2) Fallback: selected tab name -> pane. Duplicate tab names are resolved in pane
    #    order (the active pane is the topmost ShellTabWindowClass in the UIA tree).
    if ($null -eq $picked -and $selName -ne '') {
        foreach ($c in $allPanes) { if ($c.name -eq $selName) { $picked = $c; break } }
    }
    # 3) Only one pane: it must be the active one.
    if ($null -eq $picked -and $allPanes.Count -eq 1) { $picked = $allPanes[0] }

    # If the tab strip template was unknown (or a tab has no strip item), derive the tab
    # identity from the active pane name so ShellWindows entry matching still works.
    if ($null -ne $picked -and $selIdx -lt 0) {
        if ($selName -eq '') { $selName = [string]$picked.name }
        for ($i = 0; $i -lt $tabNamesUia.Count; $i++) {
            if ($tabNamesUia[$i] -eq $picked.name) { $selIdx = $i; $selName = $tabNamesUia[$i]; break }
        }
    }
    return @{
        tabItems = $tabItems.Count; tabNamesUia = $tabNamesUia; selIdx = $selIdx; selName = $selName
        panes = $allPanes.Count; picked = $picked; cands = $allPanes
    }
}

function Get-ListRows($list) {
    $lr = $list.Current.BoundingRectangle
    $items = @()
    try { $items = @(Find-AllType $list $CT::ListItem) } catch { }
    $rows = @()
    for ($i = 0; $i -lt $items.Count; $i++) {
        $it = $items[$i]
        try {
            if ($it.Current.IsOffscreen) { continue }
            $r = $it.Current.BoundingRectangle
            if ($r.IsEmpty) { continue }
            # Keep rows that intersect the list, including a row partly tucked under the header.
            if ($r.Bottom -le ($lr.Top + 10) -or $r.Top -ge $lr.Bottom) { continue }
            $rows += @{ n = [string]$it.Current.Name; x = [int][math]::Round($r.Left); y = [int][math]::Round($r.Top); w = [int][math]::Round($r.Width); h = [int][math]::Round($r.Height) }
        } catch { }
    }
    $rows = @($rows | Sort-Object { $_.y })
    return $rows
}

function Get-SelectionNames($list) {
    $names = New-Object System.Collections.Generic.List[string]
    try {
        $sp = $list.GetCurrentPattern($SELP::Pattern)
        foreach ($el in $sp.Current.GetSelection()) {
            try { $names.Add([string]$el.Current.Name) } catch { }
        }
    } catch { }
    return $names.ToArray()
}

function Get-ScrollInfo($list) {
    try {
        $sc = $list.GetCurrentPattern($SP::Pattern)
        return @{
            pct = [double]$sc.Current.VerticalScrollPercent
            view = [double]$sc.Current.VerticalViewSize
            scrollable = [bool]$sc.Current.VerticallyScrollable
        }
    } catch { return @{ pct = 0.0; view = 0.0; scrollable = $false } }
}

function Get-ViewNames($list, [int]$max = 50000) {
    # Generic List + Add: PowerShell's += copies the whole array on every item, which turns a
    # several-thousand-item folder into O(n^2) work. 50000 is a hard safety cap; hitting it is
    # reported as truncated and the controller hides the index for the folder (a partial order
    # would map letters to wrong rows).
    $names = New-Object System.Collections.Generic.List[string]
    $icp = $list.GetCurrentPattern($IC::Pattern)
    $cur = $icp.FindItemByProperty($null, $null, $null)
    $truncated = $false
    while ($null -ne $cur) {
        $names.Add([string]$cur.Current.Name)
        if ($names.Count -ge $max) { $truncated = $true; break }
        $cur = $icp.FindItemByProperty($cur, $null, $null)
    }
    return @{ names = $names.ToArray(); truncated = $truncated }
}

function Handle-State($req) {
    $hwnd = [long]$req.hwnd
    $shell = Get-Shell
    $entries = @(Get-WindowEntries $shell $hwnd)
    if ($entries.Count -eq 0) {
        # A stale Shell.Application wrapper is reset by Get-WindowEntries; retry once with a
        # fresh one so an Explorer restart / tab close does not look like a dead window.
        $shell = Get-Shell
        $entries = @(Get-WindowEntries $shell $hwnd)
    }
    if ($entries.Count -eq 0) {
        return @{ id = $req.id; ok = $false; code = 'no-window'; error = 'ShellWindows has no entry for this HWND'; hwnd = $hwnd }
    }
    $info = @()
    foreach ($e in $entries) { $info += (Get-EntryInfo $e) }
    $tabNames = @($info | ForEach-Object { $_.name })

    $uiaOk = $true
    $view = $null
    try {
        $win = $AE::FromHandle([IntPtr]$hwnd)
        $view = Get-ActiveView $win
    } catch { $uiaOk = $false }

    # Choose the ShellWindows entry that belongs to the active tab.
    $idx = Resolve-ActiveEntryIndex $view $info $entries.Count
    $w = $entries[$idx]
    $chosen = $info[$idx]

    $doc = $null; $folder = $null
    try { $doc = $w.Document } catch { }
    try { if ($null -ne $doc) { $folder = $doc.Folder } } catch { }
    $loc = [string]$chosen.loc
    $path = Get-UrlPath $loc
    $isFs = ($null -ne $path) -and ($null -ne $folder)
    $name = [string]$chosen.name

    $comItems = New-Object System.Collections.Generic.List[object]
    if ($isFs) {
        # Per-item COM access is ~1.7 ms each: a 5000-item folder (System32) spent ~9 s reading
        # names and ~9 s more reading folder flags through Shell items. The filesystem gives the
        # same facts (name + directory flag) in ~0.2 s. This list is only a content snapshot for
        # change detection and the folder map; the *display order* always comes from the UIA view
        # in Handle-View, so the index still mirrors exactly what Explorer shows.
        try {
            foreach ($e in [System.IO.Directory]::EnumerateFileSystemEntries($path)) {
                $en = [System.IO.Path]::GetFileName($e)
                $ef = $false
                try { $ef = (([System.IO.File]::GetAttributes($e) -band [System.IO.FileAttributes]::Directory) -ne 0) } catch { }
                $comItems.Add(@{ n = $en; f = $ef })
            }
        } catch {
            # Defensive fallback for a shell folder whose filesystem path cannot be enumerated.
            try {
                $folderItems = $folder.Items()
                $count = [int]$folderItems.Count
                for ($i = 0; $i -lt $count; $i++) {
                    $it = $folderItems.Item($i)
                    $n = ''; try { $n = [string]$it.Name } catch { }
                    $comItems.Add(@{ n = $n; f = (Test-RealFolder $it) })
                }
            } catch {
                return @{ id = $req.id; ok = $false; code = 'enum-failed'; error = $_.Exception.Message; hwnd = $hwnd; tab = $idx; tabCount = $entries.Count; loc = $loc; tabNames = $tabNames }
            }
        }
    }

    $picked = $null; $list = $null
    if ($uiaOk -and $null -ne $view) { $picked = $view.picked }
    # Only a real filesystem folder may expose a list. A virtual root (Home / Gallery) can
    # still have a hidden folder tab's pane/list somewhere in the UIA tree; never read it.
    if ($isFs -and $null -ne $picked) { $list = $picked.list }

    # View mode + sort metadata.  Only the active list is inspected for column headers, so
    # a hidden folder tab's headers can never leak into this state.  The app uses this to
    # decide whether the index is applicable at all (Details + Name column, either
    # direction) and never changes the sort or the view itself.
    $viewMode = -1
    try { if ($null -ne $doc) { $viewMode = [int]$doc.CurrentViewMode } } catch { }
    $columns = @()
    $sortColumn = ''; $sortStatus = ''; $sortDir = ''
    if ($null -ne $list) {
        try {
            $hc = New-Object System.Windows.Automation.PropertyCondition($AE::ClassNameProperty, 'UIColumnHeader')
            foreach ($cel in @($list.FindAll($TS::Descendants, $hc))) {
                $cn = ''; $ca = ''; $cs = ''
                try { $cn = [string]$cel.Current.Name } catch { }
                try { $ca = [string]$cel.Current.AutomationId } catch { }
                try { $cs = [string]$cel.Current.ItemStatus } catch { }
                $columns += @{ name = $cn; aid = $ca; status = $cs }
                if ($cs -ne '' -and $sortColumn -eq '') { $sortColumn = $ca; $sortStatus = $cs }
            }
        } catch { }
        if ($sortStatus -ne '') {
            if ($sortStatus -match '(?i)升序|ascending|\basc\b') { $sortDir = 'asc' }
            elseif ($sortStatus -match '(?i)降序|descending|\bdesc\b') { $sortDir = 'desc' }
        }
    }
    $details = (($viewMode -eq 4) -or ($viewMode -lt 0)) -and ($columns.Count -ge 2)

    $res = @{
        id = $req.id; ok = $true; hwnd = $hwnd
        tab = $idx; tabCount = $entries.Count; tabNames = $tabNames
        loc = $loc; path = $path; name = $name; isFs = [bool]$isFs
        comItems = $comItems.ToArray()
        uiaOk = [bool]$uiaOk
        viewMode = $viewMode; details = [bool]$details
        columns = $columns; sortColumn = $sortColumn; sortStatus = $sortStatus; sortDir = $sortDir
        pane = ''
        list = $null; header = $null; rows = @(); scroll = $null; selection = @()
    }
    if ($null -ne $picked) { $res.pane = [string]$picked.name }
    if (-not $isFs) {
        $res.code = 'non-filesystem'
    } elseif ($null -ne $list) {
        $listRect = Get-Rect $list
        $res.list = $listRect
        $hdr = $null
        try {
            $hs = @(Find-AllType $list $CT::Header)
            if ($hs.Count -gt 0) { $hdr = Get-Rect $hs[0] }
        } catch { }
        $res.header = $hdr
        $res.rows = @(Get-ListRows $list)
        $res.scroll = Get-ScrollInfo $list
        $res.selection = @(Get-SelectionNames $list)
    } else {
        # A filesystem folder was reported, but no UIItemsView was found for the active pane
        # (e.g. the view has not finished loading). The app retries on the next poll.
        $res.code = 'no-list'
    }
    return $res
}

function Handle-View($req) {
    $hwnd = [long]$req.hwnd
    $haveExpectTab = $false; $expectTab = 0
    try { if ($null -ne $req.expectTab) { $expectTab = [int]$req.expectTab; $haveExpectTab = $true } } catch { }
    $expectPath = ''
    try { if ($null -ne $req.expectPath) { $expectPath = [string]$req.expectPath } } catch { }
    try {
        $shell = Get-Shell
        $entries = @(Get-WindowEntries $shell $hwnd)
        $info = @(); foreach ($e in $entries) { $info += (Get-EntryInfo $e) }
        $win = $AE::FromHandle([IntPtr]$hwnd)
        $view = Get-ActiveView $win
        $picked = $view.picked
        $tabIdx = Resolve-ActiveEntryIndex $view $info $entries.Count
        $chosen = @{ loc = ''; name = '' }
        if ($entries.Count -gt 0) { $chosen = $info[$tabIdx] }
        $tabName = [string]$chosen.name
        $path = Get-UrlPath ([string]$chosen.loc)
        $isFs = ($null -ne $path)

        # Context guard: the caller built its COM signature / sort decision from a specific tab
        # and folder. If the active tab changed between the state and view calls, reject the view
        # instead of pairing two different folders.
        if ($haveExpectTab -and $expectTab -ne $tabIdx) {
            return @{ id = $req.id; ok = $false; code = 'context-changed'; error = 'Active tab changed'; hwnd = $hwnd; tab = $tabIdx; tabName = $tabName; path = $path }
        }
        if ($expectPath -ne '' -and -not [string]::Equals($expectPath, [string]$path, [System.StringComparison]::OrdinalIgnoreCase)) {
            return @{ id = $req.id; ok = $false; code = 'context-changed'; error = 'Active folder changed'; hwnd = $hwnd; tab = $tabIdx; tabName = $tabName; path = $path }
        }
        if (-not $isFs) {
            return @{ id = $req.id; ok = $false; code = 'non-filesystem'; error = 'Active tab is not a filesystem folder'; hwnd = $hwnd; tab = $tabIdx; tabName = $tabName; path = $null; pane = '' }
        }
        if ($null -eq $picked -or $null -eq $picked.list) {
            $paneName = ''
            if ($null -ne $picked) { $paneName = [string]$picked.name }
            return @{ id = $req.id; ok = $false; code = 'no-list'; error = 'No file list found for the active tab'; hwnd = $hwnd; tab = $tabIdx; tabName = $tabName; path = $path; pane = $paneName }
        }

        $list = $picked.list
        $names = New-Object System.Collections.Generic.List[string]
        $truncated = $false; $fallback = $false
        try {
            $r = Get-ViewNames $list
            foreach ($n in @($r.names)) { $names.Add([string]$n) }
            $truncated = [bool]$r.truncated
        } catch {
            # ItemContainerPattern can be unavailable in exotic views. Fall back to Shell items
            # of the ACTIVE tab (never entries[0], which may be another tab).
            $fallback = $true
            [Console]::Error.WriteLine("view ICP failed: $($_.Exception.Message)")
            try {
                if ($entries.Count -gt 0) {
                    foreach ($it in $entries[$tabIdx].Document.Folder.Items()) { $names.Add([string]$it.Name) }
                }
            } catch { }
        }
        return @{ id = $req.id; ok = $true; hwnd = $hwnd; viewNames = $names.ToArray(); truncated = [bool]$truncated; fallback = [bool]$fallback; pane = [string]$picked.name; tab = $tabIdx; tabName = $tabName; path = $path }
    } catch {
        return @{ id = $req.id; ok = $false; code = 'view-failed'; error = $_.Exception.Message; hwnd = $hwnd }
    }
}

function Select-ViewItem($list, [int]$viewIndex, [string]$name) {
    # Select exactly one row, preferring the realized row whose Name matches the target (the list
    # is scrolled so the target is in the realized window). Falls back to walking the item
    # container to the known view index if realization lagged behind the scroll.
    $item = $null
    if ($name -ne '') {
        try {
            foreach ($it in @(Find-AllType $list $CT::ListItem)) {
                try {
                    if ([string]$it.Current.Name -eq $name) { $item = $it; break }
                } catch { }
            }
        } catch { }
    }
    if ($null -eq $item -and $viewIndex -ge 0) {
        try {
            $icp = $list.GetCurrentPattern($IC::Pattern)
            $cur = $icp.FindItemByProperty($null, $null, $null)
            $i = 0
            while ($null -ne $cur -and $i -lt $viewIndex) {
                $cur = $icp.FindItemByProperty($cur, $null, $null)
                $i++
            }
            if ($i -eq $viewIndex) { $item = $cur }
        } catch { }
    }
    if ($null -eq $item) {
        return @{ ok = $false; error = 'target-not-found'; selected = @(Get-SelectionNames $list) }
    }
    try {
        $sip = $item.GetCurrentPattern($SIP::Pattern)
        $sip.Select()
        Start-Sleep -Milliseconds 25
        return @{ ok = $true; error = ''; selected = @(Get-SelectionNames $list) }
    } catch {
        return @{ ok = $false; error = $_.Exception.Message; selected = @(Get-SelectionNames $list) }
    }
}

function Handle-Scroll($req) {
    $hwnd = [long]$req.hwnd
    $pct = 0.0
    try { $pct = [double]$req.pct } catch { $pct = 0.0 }
    if ($pct -lt 0.0) { $pct = 0.0 }
    if ($pct -gt 100.0) { $pct = 100.0 }
    $wantSelect = $false
    $selectIndex = -1
    $selectName = ''
    try { $wantSelect = [bool]$req.select } catch { }
    try { $selectIndex = [int]$req.selectIndex } catch { $selectIndex = -1 }
    try { $selectName = [string]$req.selectName } catch { $selectName = '' }
    try {
        $win = $AE::FromHandle([IntPtr]$hwnd)
        $view = Get-ActiveView $win
        $picked = $view.picked
        if ($null -eq $picked -or $null -eq $picked.list) {
            return @{ id = $req.id; ok = $false; code = 'no-list'; error = 'No file list found for the active tab'; hwnd = $hwnd }
        }
        $list = $picked.list
        $sc = $list.GetCurrentPattern($SP::Pattern)
        if (-not $sc.Current.VerticallyScrollable) {
            # A short folder (everything fits on screen) has nothing to scroll, but a click on a
            # letter must still select the target row (1.4.0 regression fix). All rows are realized
            # here, so select directly and report success so the controller applies the selection
            # and logs/toasts exactly like a scrollable jump.
            $selShort = @(Get-SelectionNames $list)
            $selectOk = $null
            $selectError = ''
            if ($wantSelect) {
                $sr = Select-ViewItem $list $selectIndex $selectName
                $selectOk = [bool]$sr.ok
                $selectError = [string]$sr.error
                $selShort = @($sr.selected)
            }
            $actualShort = 0.0
            try {
                $actualShort = [double]$sc.Current.VerticalScrollPercent
                if ($actualShort -lt 0.0) { $actualShort = 0.0 }
            } catch { }
            return @{ id = $req.id; ok = $true; hwnd = $hwnd; pct = $actualShort; selection = $selShort; selectOk = $selectOk; selectError = $selectError; notScrollable = $true }
        }
        $sc.SetScrollPercent(-1.0, $pct)
        # Give Explorer a moment to realize the rows around the new scroll position so the target
        # row exists as a UIA ListItem before we try to select it.
        Start-Sleep -Milliseconds 25
        $sc = $list.GetCurrentPattern($SP::Pattern)
        $actual = 0.0
        try { $actual = [double]$sc.Current.VerticalScrollPercent } catch { }
        $sel = @(Get-SelectionNames $list)
        $selectOk = $null
        $selectError = ''
        if ($wantSelect) {
            $sr = Select-ViewItem $list $selectIndex $selectName
            $selectOk = [bool]$sr.ok
            $selectError = [string]$sr.error
            $sel = @($sr.selected)
            if ($selectOk) {
                # Selecting can make a provider scroll the row into view; if that nudged the list
                # away from the alignment we just set, put the scroll back. The selected row is at
                # the target position and therefore visible, so selection is preserved.
                try {
                    $sc2 = $list.GetCurrentPattern($SP::Pattern)
                    $after = [double]$sc2.Current.VerticalScrollPercent
                    if ([math]::Abs($after - $actual) -gt 0.15) {
                        $sc2.SetScrollPercent(-1.0, $actual)
                        Start-Sleep -Milliseconds 20
                        $sc3 = $list.GetCurrentPattern($SP::Pattern)
                        $actual = [double]$sc3.Current.VerticalScrollPercent
                    }
                } catch { }
            }
        }
        return @{ id = $req.id; ok = $true; hwnd = $hwnd; pct = $actual; selection = $sel; selectOk = $selectOk; selectError = $selectError }
    } catch {
        return @{ id = $req.id; ok = $false; code = 'scroll-failed'; error = $_.Exception.Message; hwnd = $hwnd }
    }
}

function Handle-Diag($req) {
    $shell = Get-Shell
    $all = @()
    try { $all = @($shell.Windows()) } catch { $all = @() }
    $rows = @()
    foreach ($w in $all) {
        $r = @{ hwnd = 0; loc = ''; name = ''; count = -1 }
        try { $r.hwnd = [long]$w.HWND } catch { }
        try { $r.loc = [string]$w.LocationURL } catch { }
        try { $r.name = [string]$w.LocationName } catch { }
        try { $r.count = [int]$w.Document.Folder.Items().Count } catch { }
        $rows += $r
    }
    return @{ id = $req.id; ok = $true; count = $rows.Count; windows = $rows }
}

while ($true) {
    $line = $null
    try { $line = [Console]::In.ReadLine() } catch { break }
    if ($null -eq $line) { break }
    $line = $line.Trim()
    if ($line -eq '') { continue }
    $req = $null
    try { $req = $line | ConvertFrom-Json } catch {
        Write-Reply @{ id = 0; ok = $false; code = 'bad-json'; error = 'Invalid JSON request' }
        continue
    }
    $cmd = ''
    try { $cmd = [string]$req.cmd } catch { }
    try {
        switch ($cmd) {
            'ping' { Write-Reply @{ id = $req.id; ok = $true; pong = $true; pid = $PID } }
            'state' { Write-Reply (Handle-State $req) }
            'view' { Write-Reply (Handle-View $req) }
            'scroll' { Write-Reply (Handle-Scroll $req) }
            'diag' { Write-Reply (Handle-Diag $req) }
            'quit' { Write-Reply @{ id = $req.id; ok = $true; bye = $true }; break }
            default { Write-Reply @{ id = $req.id; ok = $false; code = 'unknown-cmd'; error = "Unknown command: $cmd" } }
        }
    } catch {
        try { Write-Reply @{ id = $req.id; ok = $false; code = 'exception'; error = $_.Exception.Message } } catch { }
    }
    if ($cmd -eq 'quit') { break }
}
