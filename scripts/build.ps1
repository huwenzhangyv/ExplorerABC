<#
.SYNOPSIS
    Builds ExplorerABC (Release) and prints the resulting executable path.

.DESCRIPTION
    Locates the repository root from this script's location, checks that the .NET SDK is
    available, runs `dotnet build` for src\ExplorerABC\ExplorerABC.csproj and verifies that
    ExplorerABC.exe was produced.

    Requires: .NET 8 SDK (Windows Desktop). Works with Windows PowerShell 5.1 and PowerShell 7+.

.PARAMETER Clean
    Remove src\ExplorerABC\bin and src\ExplorerABC\obj before building.

.PARAMETER Configuration
    Build configuration: Debug or Release. Default: Release.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -Clean

.NOTES
    Built executable: src\ExplorerABC\bin\<Configuration>\net8.0-windows\ExplorerABC.exe
#>
[CmdletBinding()]
param(
    [switch]$Clean,
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($PSScriptRoot)) {
    throw 'Run this script as a file (powershell -File scripts\build.ps1); $PSScriptRoot is empty.'
}
$repoRoot = [System.IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$projectDir = [System.IO.Path]::GetFullPath((Join-Path $repoRoot 'src\ExplorerABC'))
$project = Join-Path $projectDir 'ExplorerABC.csproj'
if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
    throw "Project file not found: $project"
}

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($null -eq $dotnet) {
    throw 'dotnet was not found on PATH. Install the .NET 8 SDK (Windows Desktop) and run this script again.'
}
$dotnetVersion = (& dotnet --version | Out-String).Trim()
if ($LASTEXITCODE -ne 0) {
    throw "dotnet --version failed (exit code $LASTEXITCODE): $dotnetVersion"
}
Write-Host ("[build] repo    : {0}" -f $repoRoot)
Write-Host ("[build] project : {0}" -f $project)
Write-Host ("[build] dotnet  : {0} ({1})" -f $dotnetVersion, $dotnet.Source)

if ($Clean) {
    $prefix = $projectDir.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    foreach ($name in @('bin', 'obj')) {
        $target = [System.IO.Path]::GetFullPath((Join-Path $projectDir $name))
        if (-not $target.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to remove a path outside the project directory: $target"
        }
        if (Test-Path -LiteralPath $target) {
            Write-Host ("[build] removing {0}" -f $target)
            Remove-Item -LiteralPath $target -Recurse -Force
        }
    }
}

Push-Location $repoRoot
try {
    Write-Host ("[build] dotnet build -c {0}" -f $Configuration)
    & dotnet build $project -c $Configuration
    $buildExit = $LASTEXITCODE
}
finally {
    Pop-Location
}
if ($null -eq $buildExit -or $buildExit -ne 0) {
    throw "dotnet build failed with exit code $buildExit."
}

$exe = [System.IO.Path]::GetFullPath((Join-Path $projectDir ("bin\{0}\net8.0-windows\ExplorerABC.exe" -f $Configuration)))
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw "Build reported success but the executable was not found: $exe"
}
$exeInfo = Get-Item -LiteralPath $exe
Write-Host ''
Write-Host '[build] OK'
Write-Host ("[build] executable: {0}" -f $exe)
Write-Host ("[build] size      : {0:N0} bytes" -f $exeInfo.Length)
Write-Host ("[build] run       : & '{0}'" -f $exe)
