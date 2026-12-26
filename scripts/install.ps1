<#
.SYNOPSIS
    Installs ExplorerABC for the current user (no administrator rights needed).

.DESCRIPTION
    Run this script from the extracted release folder (next to ExplorerABC.exe):
        powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
    or point it at a release folder:
        powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -Source .\ExplorerABC-v1.5.0-win-x64

    It copies the release to %LOCALAPPDATA%\Programs\ExplorerABC, creates a Desktop shortcut and a
    Start Menu shortcut, and optionally registers the app to start with Windows. No files outside
    the current user's profile are touched, and no administrator rights are required.

    To remove the app again run uninstall.ps1 from the installed folder (or from the release folder).

.PARAMETER Source
    Folder that contains ExplorerABC.exe. Defaults to the folder of this script.

.PARAMETER StartWithWindows
    Also start ExplorerABC automatically when you sign in (HKCU Run key).

.PARAMETER NoShortcuts
    Do not create Desktop / Start Menu shortcuts.

.PARAMETER NoLaunch
    Do not start ExplorerABC after installing.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -StartWithWindows
#>
[CmdletBinding()]
param(
    [string]$Source = '',
    [switch]$StartWithWindows,
    [switch]$NoShortcuts,
    [switch]$NoLaunch
)

$ErrorActionPreference = 'Stop'
$appName = 'ExplorerABC'
$target = Join-Path $env:LOCALAPPDATA ('Programs\' + $appName)

if ([string]::IsNullOrWhiteSpace($Source)) {
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'ExplorerABC.exe') -PathType Leaf) {
        $Source = $PSScriptRoot
    }
    else {
        throw "ExplorerABC.exe was not found next to install.ps1. Run install.ps1 from the extracted release folder, or pass -Source <release-folder>."
    }
}
$Source = [System.IO.Path]::GetFullPath($Source)
$sourceExe = Join-Path $Source 'ExplorerABC.exe'
if (-not (Test-Path -LiteralPath $sourceExe -PathType Leaf)) {
    throw "ExplorerABC.exe was not found in $Source. Pass -Source <release-folder>."
}

Write-Host ("[install] source : {0}" -f $Source)
Write-Host ("[install] target : {0}" -f $target)

# Stop an older installed copy (never touch a copy running from another folder).
$targetPrefix = $target.TrimEnd('\') + '\'
Get-Process -Name $appName -ErrorAction SilentlyContinue | ForEach-Object {
    try {
        if ($_.Path -and $_.Path.StartsWith($targetPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            Write-Host ("[install] stopping old instance pid={0}" -f $_.Id)
            Stop-Process -Id $_.Id -Force
        }
    }
    catch { }
}
Start-Sleep -Milliseconds 300

New-Item -ItemType Directory -Path $target -Force | Out-Null
foreach ($item in @('ExplorerABC.exe', 'README.md', 'CHANGELOG.md', 'LICENSE', 'install.ps1', 'uninstall.ps1')) {
    $src = Join-Path $Source $item
    if (Test-Path -LiteralPath $src -PathType Leaf) {
        Copy-Item -LiteralPath $src -Destination (Join-Path $target $item) -Force
    }
}
$exe = Join-Path $target 'ExplorerABC.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw "Install failed: $exe was not copied."
}
Write-Host ("[install] copied : {0}" -f $exe)

if (-not $NoShortcuts) {
    try {
        $shell = New-Object -ComObject WScript.Shell
        $shortcuts = @(
            (Join-Path ([Environment]::GetFolderPath('Desktop')) ($appName + '.lnk')),
            (Join-Path ([Environment]::GetFolderPath('Programs')) ($appName + '.lnk'))
        )
        foreach ($lnk in $shortcuts) {
            $dir = Split-Path -Parent $lnk
            if (-not (Test-Path -LiteralPath $dir)) { continue }
            $sc = $shell.CreateShortcut($lnk)
            $sc.TargetPath = $exe
            $sc.WorkingDirectory = $target
            $sc.IconLocation = ($exe + ',0')
            $sc.Description = 'ExplorerABC - A-Z index bar for Windows 11 File Explorer'
            $sc.Save()
            Write-Host ("[install] shortcut: {0}" -f $lnk)
        }
    }
    catch {
        Write-Warning ("Could not create shortcuts: {0}" -f $_.Exception.Message)
    }
}

$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if ($StartWithWindows) {
    New-Item -Path $runKey -Force | Out-Null
    Set-ItemProperty -Path $runKey -Name $appName -Value ('"' + $exe + '"')
    Write-Host '[install] autostart: enabled (HKCU Run)'
}
else {
    $existing = Get-ItemProperty -Path $runKey -Name $appName -ErrorAction SilentlyContinue
    if ($null -ne $existing) {
        Remove-ItemProperty -Path $runKey -Name $appName -ErrorAction SilentlyContinue
        Write-Host '[install] autostart: removed (use -StartWithWindows to enable)'
    }
}

if (-not $NoLaunch) {
    Start-Sleep -Milliseconds 400
    Start-Process -FilePath $exe -WorkingDirectory $target
    Write-Host '[install] started: the tray icon appears; open any folder in File Explorer.'
}

Write-Host ''
Write-Host '[install] OK'
Write-Host '  Launch      : double-click the ExplorerABC shortcut, or ExplorerABC.exe in the folder above.'
Write-Host '  Use         : open a folder in File Explorer (Details view, wide enough); the A-Z bar appears on the right.'
Write-Host '  Exit        : right-click the tray icon -> Exit.'
Write-Host '  Uninstall   : run uninstall.ps1 from the installed folder (or from the release folder).'
