param([string]$GameDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'common.ps1')
$GameDir = Get-GameDirectory -GameDir $GameDir -ProjectRoot $root
$dotnet = Get-DotNetExecutable -ProjectRoot $root
$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$env:DOTNET_CLI_HOME = Join-Path $root 'runtime\dotnet-home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
$env:NUGET_PACKAGES = Join-Path $root 'runtime\nuget'
& $dotnet build (Join-Path $root 'mod\AlphaDefectBridge\AlphaDefectBridge.csproj') -c Release --nologo --verbosity minimal "-p:GameDataDir=$GameDir\data_sts2_windows_x86_64"
if ($LASTEXITCODE -ne 0) { throw 'Mod build failed' }
$package = Join-Path $root 'dist\AlphaDefectBridge'
New-Item -ItemType Directory -Force -Path $package | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'mod\AlphaDefectBridge\bin\Release\net9.0\AlphaDefectBridge.dll') -Destination $package
Copy-Item -LiteralPath (Join-Path $root 'mod\AlphaDefectBridge\mod_manifest.json') -Destination (Join-Path $package 'AlphaDefectBridge.json')
Copy-Item -LiteralPath (Join-Path $root 'AlphaDefect-Public\game-v0.114.0\engine\catalog\vocab.txt'),(Join-Path $root 'AlphaDefect-Public\game-v0.114.0\engine\catalog\aliases.txt'),(Join-Path $root 'AlphaDefect-Public\game-v0.114.0\engine\catalog\no_downside_relics.txt') -Destination $package
Write-Output "Package: $package"
Copy-Item -LiteralPath (Join-Path $root 'AlphaDefect-Public\LICENSE') -Destination (Join-Path $package 'AlphaDefect-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $root 'mod\AlphaDefectBridge\Actions\THIRD_PARTY_NOTICE.txt') -Destination $package
