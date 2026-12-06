<#
.SYNOPSIS
    Copies the built mod into the game's mods folder.
.DESCRIPTION
    Copies ONLY bin\Release\CombatOnlyGamemodes.dll to <GameDir>\mods\CombatOnlyGamemodes\.
    Nothing else in that folder is touched: modes.json there holds the players' game modes and is never
    overwritten or removed. Build first:  dotnet build CombatOnlyGamemodes.csproj -c Release
.PARAMETER GameDir
    Where Melvor Idle 2 is installed.
#>
param(
    [string]$GameDir = 'E:\Steam\steamapps\common\Melvor Idle 2'
)

$ErrorActionPreference = 'Stop'

$dll = Join-Path $PSScriptRoot 'bin\Release\CombatOnlyGamemodes.dll'
if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) {
    throw "Not built yet: $dll is missing. Run: dotnet build CombatOnlyGamemodes.csproj -c Release"
}
if (-not (Test-Path -LiteralPath $GameDir -PathType Container)) {
    throw "The game folder was not found: $GameDir (pass -GameDir)"
}

$target = Join-Path $GameDir 'mods\CombatOnlyGamemodes'
New-Item -ItemType Directory -Path $target -Force | Out-Null
Copy-Item -LiteralPath $dll -Destination (Join-Path $target 'CombatOnlyGamemodes.dll') -Force
Write-Host "Copied CombatOnlyGamemodes.dll to $target"
