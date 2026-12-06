#Requires -Version 7
<#
.SYNOPSIS
    Builds the mod and packs the release zip.
.DESCRIPTION
    Builds CombatOnlyGameModes.csproj in Release, then writes dist\CombatOnlyGameModes-<Version>.zip (Version from
    the csproj) holding exactly two entries:
        mods/CombatOnlyGameModes/CombatOnlyGameModes.dll
        mods/CombatOnlyGameModes/README.txt
    Players extract it into the game folder. Fails if the build fails, if the DLL's product version is not the
    csproj version, or if the zip holds anything else. Writes only inside this repository.
#>

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$project = Join-Path $PSScriptRoot 'CombatOnlyGameModes.csproj'
$dll = Join-Path $PSScriptRoot 'bin\Release\CombatOnlyGameModes.dll'
$readme = Join-Path $PSScriptRoot 'README.txt'

$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version |
    Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> found in $project" }
$version = $version.Trim()

dotnet build $project -c Release
if ($LASTEXITCODE -ne 0) { throw "The build failed (exit code $LASTEXITCODE); nothing was packed." }

foreach ($file in $dll, $readme) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing: $file" }
}
$productVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($dll).ProductVersion
if ($productVersion -ne $version) {
    throw "The DLL's product version is '$productVersion', the csproj says '$version'."
}

# entry name -> file on disk; nothing else goes into the zip
$entries = [ordered]@{
    'mods/CombatOnlyGameModes/CombatOnlyGameModes.dll' = $dll
    'mods/CombatOnlyGameModes/README.txt'              = $readme
}

$dist = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Path $dist -Force | Out-Null
$zipPath = Join-Path $dist "CombatOnlyGameModes-$version.zip"
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }

$zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in $entries.Keys) {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, $entries[$name], $name, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
}
finally { $zip.Dispose() }

# Read the zip back: exactly the expected entries, nothing more.
$zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
try { $actual = @($zip.Entries | ForEach-Object FullName) }
finally { $zip.Dispose() }
$expected = @($entries.Keys)
if (($actual -join "`n") -cne ($expected -join "`n")) {
    Remove-Item -LiteralPath $zipPath -Force
    throw "The zip would contain:`n  $($actual -join "`n  ")`nexpected exactly:`n  $($expected -join "`n  ")"
}

Write-Host "Packed $zipPath"
$actual | ForEach-Object { Write-Host "  $_" }
