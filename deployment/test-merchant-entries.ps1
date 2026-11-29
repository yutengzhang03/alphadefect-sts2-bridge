param([string]$GameDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'common.ps1')
$GameDir = Get-GameDirectory -GameDir $GameDir -ProjectRoot $root
$dotnet = Get-DotNetExecutable -ProjectRoot $root
$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$env:DOTNET_CLI_HOME = Join-Path $root 'runtime\dotnet-home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
$env:NUGET_PACKAGES = Join-Path $root 'runtime\nuget'
& $dotnet run --project (Join-Path $root 'tests\MerchantEntries\MerchantEntries.csproj') -c Release "-p:GameDataDir=$GameDir\data_sts2_windows_x86_64"
if ($LASTEXITCODE -ne 0) { throw 'Merchant-entry regression tests failed' }
