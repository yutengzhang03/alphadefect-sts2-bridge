$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$env:DOTNET_ROOT = Join-Path $projectRoot 'runtime\dotnet'
$env:DOTNET_CLI_HOME = Join-Path $projectRoot 'runtime\dotnet-home'
$env:NUGET_PACKAGES = Join-Path $projectRoot 'runtime\nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:STS2_USER_DIR = Join-Path $projectRoot 'runtime\headless-user'
$gameCache = Join-Path $projectRoot 'runtime\game\v0.114.0'
$source = Join-Path $projectRoot 'AlphaDefect-Public\game-v0.114.0\engine\Sts2Headless'
& (Join-Path $env:DOTNET_ROOT 'dotnet.exe') build $source -c Release "-p:Sts2GameDir=$gameCache" '-p:Sts2GameVersion=v0.114.0'
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& (Join-Path $env:DOTNET_ROOT 'dotnet.exe') (Join-Path $source 'bin\Release\net9.0\Sts2Headless.dll') selfcheck
exit $LASTEXITCODE
