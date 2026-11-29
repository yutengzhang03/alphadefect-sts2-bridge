param([string]$GameDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'common.ps1')
$GameDir = Get-GameDirectory -GameDir $GameDir -ProjectRoot $root
$release = Get-Content -LiteralPath (Join-Path $GameDir 'release_info.json') -Raw | ConvertFrom-Json
if ($release.version -ne 'v0.114.0') { throw "This build is verified for v0.114.0, found $($release.version). Rebuild and validate before installing." }
if (Get-Process -Name SlayTheSpire2 -ErrorAction SilentlyContinue) { throw 'Please close the game before installing/updating this Mod.' }
$package = Join-Path $root 'dist\AlphaDefectBridge'
if (!(Test-Path -LiteralPath (Join-Path $package 'AlphaDefectBridge.dll'))) { throw 'Run deployment\build.ps1 first.' }
$target = Join-Path $GameDir 'mods\AlphaDefectBridge'
New-Item -ItemType Directory -Force -Path $target | Out-Null
foreach ($name in @('AlphaDefectBridge.dll','AlphaDefectBridge.json','vocab.txt','aliases.txt','no_downside_relics.txt','AlphaDefect-LICENSE.txt','THIRD_PARTY_NOTICE.txt')) {
    Copy-Item -LiteralPath (Join-Path $package $name) -Destination (Join-Path $target $name) -Force
}
Write-Output "Installed AlphaDefectBridge to $target"
