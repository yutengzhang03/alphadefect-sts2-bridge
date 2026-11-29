# Shared Windows paths; safe to dot-source from Windows PowerShell 5.1.
function Assert-GameDirectory {
    param([Parameter(Mandatory = $true)][string]$Candidate, [string]$Source = 'GameDir')
    $expanded = [Environment]::ExpandEnvironmentVariables($Candidate)
    $valid = (Test-Path -LiteralPath ([IO.Path]::Combine($expanded, 'release_info.json')) -PathType Leaf) -and
             (Test-Path -LiteralPath ([IO.Path]::Combine($expanded, 'SlayTheSpire2.exe')) -PathType Leaf)
    if (!$valid) {
        throw "$Source does not point to a Slay the Spire 2 installation: $Candidate. Supply -GameDir with the folder containing SlayTheSpire2.exe and release_info.json."
    }
    return (Resolve-Path -LiteralPath $expanded).Path
}

function Get-GameDirectory {
    param([string]$GameDir, [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot))
    if (![string]::IsNullOrWhiteSpace($GameDir)) {
        return Assert-GameDirectory -Candidate $GameDir -Source '-GameDir'
    }
    if (![string]::IsNullOrWhiteSpace($env:STS2_GAME_DIR)) {
        return Assert-GameDirectory -Candidate $env:STS2_GAME_DIR -Source 'STS2_GAME_DIR'
    }
    $settingsPath = Join-Path $ProjectRoot 'local.settings.json'
    if (Test-Path -LiteralPath $settingsPath -PathType Leaf) {
        $settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
        if (![string]::IsNullOrWhiteSpace($settings.game_dir)) {
            $configured = [Environment]::ExpandEnvironmentVariables([string]$settings.game_dir)
            if (![IO.Path]::IsPathRooted($configured)) { $configured = Join-Path $ProjectRoot $configured }
            return Assert-GameDirectory -Candidate $configured -Source 'local.settings.json game_dir'
        }
    }

    $steamRoots = New-Object 'System.Collections.Generic.List[string]'
    foreach ($entry in @(
        @{ Path = 'HKCU:\Software\Valve\Steam'; Name = 'SteamPath' },
        @{ Path = 'HKLM:\SOFTWARE\Valve\Steam'; Name = 'InstallPath' },
        @{ Path = 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam'; Name = 'InstallPath' }
    )) {
        $key = Get-ItemProperty -LiteralPath $entry.Path -ErrorAction SilentlyContinue
        if ($null -ne $key) {
            $value = $key.($entry.Name)
            if (![string]::IsNullOrWhiteSpace($value)) { [void]$steamRoots.Add($value) }
        }
    }
    foreach ($base in @(${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
        if (![string]::IsNullOrWhiteSpace($base)) { [void]$steamRoots.Add((Join-Path $base 'Steam')) }
    }
    foreach ($drive in Get-PSDrive -PSProvider FileSystem -ErrorAction SilentlyContinue) {
        if ($drive.Name -match '^[A-Za-z]$') {
            [void]$steamRoots.Add((Join-Path $drive.Root 'Steam'))
            [void]$steamRoots.Add((Join-Path $drive.Root 'SteamLibrary'))
        }
    }
    $libraries = New-Object 'System.Collections.Generic.List[string]'
    foreach ($steamRoot in ($steamRoots | Select-Object -Unique)) {
        [void]$libraries.Add($steamRoot)
        foreach ($vdfRelative in @('steamapps\libraryfolders.vdf', 'config\libraryfolders.vdf')) {
            $vdfPath = [IO.Path]::Combine($steamRoot, $vdfRelative)
            if (!(Test-Path -LiteralPath $vdfPath -PathType Leaf)) { continue }
            $vdf = Get-Content -LiteralPath $vdfPath -Raw
            # Current Steam uses "path"; older files used a numeric key.
            foreach ($match in [regex]::Matches($vdf, '(?m)^\s*"(?:path|\d+)"\s*"([^"]+)"')) {
                $library = $match.Groups[1].Value.Replace('\\', '\')
                if ([IO.Path]::IsPathRooted($library)) { [void]$libraries.Add($library) }
            }
        }
    }
    foreach ($library in ($libraries | Select-Object -Unique)) {
        $candidate = [IO.Path]::Combine($library, 'steamapps\common\Slay the Spire 2')
        if ((Test-Path -LiteralPath ([IO.Path]::Combine($candidate, 'release_info.json')) -PathType Leaf) -and
            (Test-Path -LiteralPath ([IO.Path]::Combine($candidate, 'SlayTheSpire2.exe')) -PathType Leaf)) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }
    throw 'Slay the Spire 2 was not found. Pass -GameDir to this script, set STS2_GAME_DIR to the game installation folder, or set game_dir in local.settings.json at the project root.'
}

function Get-DotNetExecutable {
    param([string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot))
    $portable = Join-Path $ProjectRoot 'runtime\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $portable -PathType Leaf) { return $portable }
    $installed = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -ne $installed) { return $installed.Source }
    throw 'The .NET SDK was not found. Install the project runtime or a .NET 9 SDK available on PATH, then rerun deployment\build.ps1.'
}
