<#
.SYNOPSIS
    Removes ExplorerABC for the current user.

.DESCRIPTION
    Stops the installed instance, removes the Desktop / Start Menu shortcuts, the HKCU autostart
    entry, the installed program folder (%LOCALAPPDATA%\Programs\ExplorerABC) and, unless
    -KeepData is passed, the local data folder (%LOCALAPPDATA%\ExplorerABC: logs and the extracted
    bridge script). No administrator rights are needed and nothing outside the user profile is
    touched.

.PARAMETER KeepData
    Keep %LOCALAPPDATA%\ExplorerABC (logs and bridge script).

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\uninstall.ps1
#>
[CmdletBinding()]
param(
    [switch]$KeepData
)

$ErrorActionPreference = 'Stop'
$appName = 'ExplorerABC'
$target = Join-Path $env:LOCALAPPDATA ('Programs\' + $appName)
$dataDir = Join-Path $env:LOCALAPPDATA $appName
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

Write-Host ("[uninstall] installed folder: {0}" -f $target)
$targetPrefix = $target.TrimEnd('\') + '\'
Get-Process -Name $appName -ErrorAction SilentlyContinue | ForEach-Object {
    try {
        if ($_.Path -and $_.Path.StartsWith($targetPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            Write-Host ("[uninstall] stopping pid={0}" -f $_.Id)
            Stop-Process -Id $_.Id -Force
        }
    }
    catch { }
}
Start-Sleep -Milliseconds 400

foreach ($lnk in @(
    (Join-Path ([Environment]::GetFolderPath('Desktop')) ($appName + '.lnk')),
    (Join-Path ([Environment]::GetFolderPath('Programs')) ($appName + '.lnk'))
)) {
    if (Test-Path -LiteralPath $lnk -PathType Leaf) {
        Remove-Item -LiteralPath $lnk -Force
        Write-Host ("[uninstall] removed shortcut: {0}" -f $lnk)
    }
}

if (Test-Path -Path $runKey) {
    $existing = Get-ItemProperty -Path $runKey -Name $appName -ErrorAction SilentlyContinue
    if ($null -ne $existing) {
        Remove-ItemProperty -Path $runKey -Name $appName -ErrorAction SilentlyContinue
        Write-Host '[uninstall] removed autostart entry'
    }
}

# Guard: only remove the two known paths under the user's profile.
if (Test-Path -LiteralPath $target) {
    $localPrefix = [System.IO.Path]::GetFullPath($env:LOCALAPPDATA).TrimEnd('\') + '\'
    $fullTarget = [System.IO.Path]::GetFullPath($target)
    if (-not $fullTarget.StartsWith($localPrefix, [System.StringComparison]::OrdinalIgnoreCase) -or
        (Split-Path -Leaf $fullTarget) -ne $appName) {
        throw "Refusing to remove unexpected path: $fullTarget"
    }
    Remove-Item -LiteralPath $fullTarget -Recurse -Force
    Write-Host ("[uninstall] removed: {0}" -f $fullTarget)
}

if (-not $KeepData -and (Test-Path -LiteralPath $dataDir)) {
    $fullData = [System.IO.Path]::GetFullPath($dataDir)
    $localPrefix = [System.IO.Path]::GetFullPath($env:LOCALAPPDATA).TrimEnd('\') + '\'
    if (-not $fullData.StartsWith($localPrefix, [System.StringComparison]::OrdinalIgnoreCase) -or
        (Split-Path -Leaf $fullData) -ne $appName) {
        throw "Refusing to remove unexpected path: $fullData"
    }
    Remove-Item -LiteralPath $fullData -Recurse -Force
    Write-Host ("[uninstall] removed data: {0}" -f $fullData)
}
elseif ($KeepData) {
    Write-Host ("[uninstall] kept data: {0}" -f $dataDir)
}

Write-Host ''
Write-Host '[uninstall] OK'
