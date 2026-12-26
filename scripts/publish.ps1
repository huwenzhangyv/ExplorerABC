<#
.SYNOPSIS
    Builds a portable release folder and .zip for ExplorerABC under dist\.

.DESCRIPTION
    Default mode: self-contained single-file win-x64 build (the target machine needs no .NET runtime).
    With -FrameworkDependent: framework-dependent build (the target machine needs the .NET 8 Desktop Runtime).

    Output:
      dist\ExplorerABC-v<Version>-<Runtime>\        ExplorerABC.exe (+ README.md, LICENSE;
                                                    framework-dependent builds also contain the .NET runtime files)
      dist\ExplorerABC-v<Version>-<Runtime>.zip    (unless -NoZip)

    -Version defaults to the <Version> value in src\ExplorerABC\ExplorerABC.csproj (currently 1.4.1).
    The existing output folder is removed first, so the result is always fresh; an existing zip is
    removed only when a new zip is being created.

    Requires: .NET 8 SDK (Windows Desktop). Compatible with Windows PowerShell 5.1 and PowerShell 7+.

.PARAMETER Version
    Release version, e.g. 1.0.0 or v1.0.0. Default: <Version> from the project file.

.PARAMETER Runtime
    .NET runtime identifier (RID). Default: win-x64.

.PARAMETER FrameworkDependent
    Publish framework-dependent instead of self-contained single-file.

.PARAMETER NoZip
    Skip creating the .zip archive. An existing zip is left untouched.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1 -Version 1.0.0 -NoZip

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1 -FrameworkDependent
#>
[CmdletBinding()]
param(
    [string]$Version = '',
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]*$')]
    [string]$Runtime = 'win-x64',
    [switch]$FrameworkDependent,
    [switch]$NoZip
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($PSScriptRoot)) {
    throw 'Run this script as a file (powershell -File scripts\publish.ps1); $PSScriptRoot is empty.'
}
$repoRoot = [System.IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$project = [System.IO.Path]::GetFullPath((Join-Path $repoRoot 'src\ExplorerABC\ExplorerABC.csproj'))
if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
    throw "Project file not found: $project"
}
$readme = Join-Path $repoRoot 'README.md'
$license = Join-Path $repoRoot 'LICENSE'
foreach ($required in @($readme, $license)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
        throw "Required release file not found: $required"
    }
}

# --- version: explicit -Version, else <Version> from the csproj --------------------------------
if ([string]::IsNullOrWhiteSpace($Version)) {
    $csprojText = Get-Content -LiteralPath $project -Raw -Encoding UTF8
    $match = [regex]::Match($csprojText, '<Version>\s*([^<]+?)\s*</Version>')
    if (-not $match.Success) {
        throw "Could not read <Version> from $project. Pass -Version explicitly, e.g. -Version 1.0.0."
    }
    $Version = $match.Groups[1].Value.Trim()
}
$Version = $Version.Trim()
if ($Version.StartsWith('v') -or $Version.StartsWith('V')) {
    $Version = $Version.Substring(1)
}
if ($Version -notmatch '^[0-9A-Za-z][0-9A-Za-z.+-]*$') {
    throw "Invalid -Version '$Version'. Use a plain version such as 1.0.0."
}

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($null -eq $dotnet) {
    throw 'dotnet was not found on PATH. Install the .NET 8 SDK (Windows Desktop) and run this script again.'
}
$dotnetVersion = (& dotnet --version | Out-String).Trim()
if ($LASTEXITCODE -ne 0) {
    throw "dotnet --version failed (exit code $LASTEXITCODE): $dotnetVersion"
}

$distRoot = [System.IO.Path]::GetFullPath((Join-Path $repoRoot 'dist'))
$releaseName = 'ExplorerABC-v{0}-{1}' -f $Version, $Runtime
$stageDir = [System.IO.Path]::GetFullPath((Join-Path $distRoot $releaseName))
$zipPath = [System.IO.Path]::GetFullPath((Join-Path $distRoot ($releaseName + '.zip')))
$selfContained = -not $FrameworkDependent
if ($FrameworkDependent) {
    $mode = 'framework-dependent (target machine needs the .NET 8 Desktop Runtime)'
}
else {
    $mode = 'self-contained single-file (target machine needs no .NET runtime)'
}

Write-Host ("[publish] repo    : {0}" -f $repoRoot)
Write-Host ("[publish] version : {0}" -f $Version)
Write-Host ("[publish] runtime : {0}" -f $Runtime)
Write-Host ("[publish] mode    : {0}" -f $mode)
Write-Host ("[publish] output  : {0}" -f $stageDir)
Write-Host ("[publish] dotnet  : {0} ({1})" -f $dotnetVersion, $dotnet.Source)

if (-not (Test-Path -LiteralPath $distRoot)) {
    New-Item -ItemType Directory -Path $distRoot -Force | Out-Null
}

# Guard: only ever delete paths directly under dist\.
$distPrefix = $distRoot.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
if (-not $stageDir.StartsWith($distPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to clean a path outside dist: $stageDir"
}
if (Test-Path -LiteralPath $stageDir) {
    Write-Host ("[publish] removing old folder: {0}" -f $stageDir)
    Remove-Item -LiteralPath $stageDir -Recurse -Force
}
if (-not $NoZip -and (Test-Path -LiteralPath $zipPath)) {
    Write-Host ("[publish] removing old zip   : {0}" -f $zipPath)
    Remove-Item -LiteralPath $zipPath -Force
}

# --- dotnet publish ----------------------------------------------------------------------------
$scValue = 'false'
if ($selfContained) { $scValue = 'true' }
$publishArgs = @(
    'publish', $project,
    '-c', 'Release',
    '-r', $Runtime,
    '--self-contained', $scValue,
    '-o', $stageDir
)
if ($selfContained) {
    # Self-contained single file: WPF/native libraries are extracted next to the temp folder at
    # first launch, so they must be embedded (IncludeNativeLibrariesForSelfExtract).
    $publishArgs += @('-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true')
}

Push-Location $repoRoot
try {
    Write-Host ("[publish] dotnet {0}" -f ($publishArgs -join ' '))
    & dotnet @publishArgs
    $publishExit = $LASTEXITCODE
}
finally {
    Pop-Location
}
if ($null -eq $publishExit -or $publishExit -ne 0) {
    if (Test-Path -LiteralPath $stageDir) {
        Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    throw "dotnet publish failed with exit code $publishExit."
}

$exePath = Join-Path $stageDir 'ExplorerABC.exe'
if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
    throw "Publish finished but ExplorerABC.exe was not found in $stageDir"
}
Copy-Item -LiteralPath $readme -Destination (Join-Path $stageDir 'README.md') -Force
Copy-Item -LiteralPath $license -Destination (Join-Path $stageDir 'LICENSE') -Force
$changelog = Join-Path $repoRoot 'CHANGELOG.md'
if (Test-Path -LiteralPath $changelog -PathType Leaf) {
    Copy-Item -LiteralPath $changelog -Destination (Join-Path $stageDir 'CHANGELOG.md') -Force
}
# Per-user installer / uninstaller travel with the portable release so "extract, run install.ps1"
# works for people who do not want to keep the exe in Downloads.
foreach ($extra in @('install.ps1', 'uninstall.ps1')) {
    $extraPath = Join-Path $repoRoot ('scripts\' + $extra)
    if (Test-Path -LiteralPath $extraPath -PathType Leaf) {
        Copy-Item -LiteralPath $extraPath -Destination (Join-Path $stageDir $extra) -Force
    }
}

$zipCreated = $false
if (-not $NoZip) {
    Write-Host ("[publish] creating zip: {0}" -f $zipPath)
    Compress-Archive -LiteralPath $stageDir -DestinationPath $zipPath -CompressionLevel Optimal
    if (-not (Test-Path -LiteralPath $zipPath -PathType Leaf)) {
        throw "Zip archive was not created: $zipPath"
    }
    $zipCreated = $true
}

function Get-DirectorySizeBytes([string]$Path) {
    $sum = (Get-ChildItem -LiteralPath $Path -Recurse -File -ErrorAction SilentlyContinue |
        Measure-Object -Property Length -Sum).Sum
    if ($null -eq $sum) { return [long]0 }
    return [long]$sum
}

$dirBytes = Get-DirectorySizeBytes $stageDir
$fileCount = @(Get-ChildItem -LiteralPath $stageDir -File).Count
Write-Host ''
Write-Host '[publish] OK'
Write-Host ("[publish] folder : {0}  ({1:N1} MB, {2} files)" -f $stageDir, ($dirBytes / 1MB), $fileCount)
Write-Host ("[publish] exe    : {0}" -f $exePath)
if ($zipCreated) {
    $zipBytes = (Get-Item -LiteralPath $zipPath).Length
    Write-Host ("[publish] zip    : {0}  ({1:N1} MB)" -f $zipPath, ($zipBytes / 1MB))
}
else {
    Write-Host '[publish] zip    : skipped (-NoZip)'
}
Write-Host ("[publish] sha256 : {0}" -f (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash)
if ($FrameworkDependent) {
    Write-Host '[publish] note   : framework-dependent build - the target machine needs the .NET 8 Desktop Runtime.'
}
else {
    Write-Host '[publish] note   : self-contained single-file build - the target machine needs no .NET runtime.'
}
