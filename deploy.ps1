<#
.SYNOPSIS
    Copies the built mod into the game's mods folder.
.DESCRIPTION
    Copies ONLY bin\Release\CombatOnlyGameModes.dll to <GameDir>\mods\CombatOnlyGameModes\.
    Nothing else in that folder is touched: modes.json there holds the players' game modes and is never
    overwritten or removed. Build first:  dotnet build CombatOnlyGameModes.csproj -c Release
.PARAMETER GameDir
    Where Melvor Idle 2 is installed. Default: the GameDir set in Local.props next to this script, else the
    standard Steam folder (the same defaults the build uses).
#>
param(
    [string]$GameDir
)

$ErrorActionPreference = 'Stop'

if (-not $GameDir) {
    $GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\Melvor Idle 2'
    $localProps = Join-Path $PSScriptRoot 'Local.props'
    if (Test-Path -LiteralPath $localProps -PathType Leaf) {
        $fromLocal = ([xml](Get-Content -LiteralPath $localProps -Raw)).Project.PropertyGroup.GameDir |
            ForEach-Object { if ($_ -is [System.Xml.XmlElement]) { $_.InnerText } else { $_ } } |
            Where-Object { $_ } | Select-Object -Last 1
        if ($fromLocal) { $GameDir = $fromLocal.Trim() }
    }
}

$dll = Join-Path $PSScriptRoot 'bin\Release\CombatOnlyGameModes.dll'
if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) {
    throw "Not built yet: $dll is missing. Run: dotnet build CombatOnlyGameModes.csproj -c Release"
}
if (-not (Test-Path -LiteralPath $GameDir -PathType Container)) {
    throw "The game folder was not found: $GameDir (pass -GameDir or set GameDir in Local.props)"
}

$target = Join-Path $GameDir 'mods\CombatOnlyGameModes'
New-Item -ItemType Directory -Path $target -Force | Out-Null
Copy-Item -LiteralPath $dll -Destination (Join-Path $target 'CombatOnlyGameModes.dll') -Force
Write-Host "Copied CombatOnlyGameModes.dll to $target"
