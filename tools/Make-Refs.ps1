<#
.SYNOPSIS
  Builds metadata-only (no IL bodies) copies of the game/mod DLLs the csproj references,
  so CI runners can compile the mod without a Beat Saber install.

.DESCRIPTION
  The DLL list is read from the HintPaths in MOSUtilityMod.csproj, so it stays in sync.
  Output mirrors the game folder, so CI can pass -p:BeatSaberDir=<OutDir>\<GameVersion>:
    <OutDir>\<GameVersion>\Beat Saber_Data\Managed\*.dll
    <OutDir>\<GameVersion>\Plugins\*.dll
    <OutDir>\<GameVersion>\Libs\*.dll
  Uses JetBrains Refasmer, installed on demand into tools\.refasmer (gitignored).

.PARAMETER GameVersion
  Versions to process. Default: every version enabled (not XML-commented) in versions.props.

.PARAMETER BSInstancesDir
  Folder holding one Beat Saber install per version. Default: the value in versions.props.

.PARAMETER OutDir
  Output root (e.g. the working copy of the BeatSaberRefs repo).

.EXAMPLE
  .\tools\Make-Refs.ps1 -OutDir ..\BeatSaberRefs
#>
[CmdletBinding()]
param(
    [string[]]$GameVersion,
    [string]$BSInstancesDir,
    [Parameter(Mandatory)][string]$OutDir
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

# versions.props: enabled versions (XML comments are skipped by the parser) and default instances dir.
[xml]$props = Get-Content (Join-Path $root 'versions.props') -Raw
$enabled = @($props.Project.PropertyGroup | ForEach-Object { $_.Condition } |
    ForEach-Object { if ($_ -match "'\$\(GameVersion\)'\s*==\s*'([^']+)'") { $Matches[1] } })
if (-not $GameVersion) { $GameVersion = $enabled }
if (-not $BSInstancesDir) {
    $BSInstancesDir = ($props.Project.PropertyGroup | Where-Object { $_.BSInstancesDir } | Select-Object -First 1).BSInstancesDir.'#text'
}

# csproj HintPaths -> relative DLL paths inside the game folder.
$map = @{ Managed = 'Beat Saber_Data\Managed'; PluginsDir = 'Plugins'; LibsDir = 'Libs' }
$csproj = Get-Content (Join-Path $root 'MOSUtilityMod.csproj') -Raw
$dlls = [regex]::Matches($csproj, '<HintPath>\$\((Managed|PluginsDir|LibsDir)\)\\([^<]+\.dll)</HintPath>') |
    ForEach-Object { Join-Path $map[$_.Groups[1].Value] $_.Groups[2].Value } | Sort-Object -Unique

# Refasmer: install into tools\.refasmer if missing.
$toolDir = Join-Path $PSScriptRoot '.refasmer'
$refasmer = Join-Path $toolDir 'refasmer.exe'
if (-not (Test-Path $refasmer)) {
    dotnet tool install JetBrains.Refasmer.CliTool --tool-path $toolDir
    if ($LASTEXITCODE) { throw 'Failed to install JetBrains.Refasmer.CliTool' }
}

foreach ($v in $GameVersion) {
    $src = Join-Path $BSInstancesDir $v
    if (-not (Test-Path $src)) { throw "No Beat Saber install for $v at $src" }
    foreach ($rel in $dlls) {
        $in = Join-Path $src $rel
        if (-not (Test-Path $in)) { Write-Host "[$v] skip (not present): $rel"; continue }
        $out = Join-Path (Join-Path $OutDir $v) $rel
        New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
        # --all keeps internal/private members too, so nothing the mod touches goes missing.
        & $refasmer --all -c -q -o $out $in
        if ($LASTEXITCODE) { throw "Refasmer failed on $in" }
        '[{0}] {1}: {2:N0} -> {3:N0} KB' -f $v, $rel, ((Get-Item $in).Length / 1KB), ((Get-Item $out).Length / 1KB)
    }
}
