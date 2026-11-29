param([switch]$NoGame, [string]$GameDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'common.ps1')
$game = Get-GameDirectory -GameDir $GameDir -ProjectRoot $root
$release = Get-Content -LiteralPath (Join-Path $game 'release_info.json') -Raw | ConvertFrom-Json
if ($release.version -ne 'v0.114.0') { throw "Game version changed to $($release.version); this Mod needs compatibility verification." }
function Test-Policy {
    try { $h = Invoke-RestMethod -Uri 'http://127.0.0.1:18740/health' -TimeoutSec 2; return ($h.ready -and $h.character -eq 'IRONCLAD' -and $h.obs_format -eq 28) } catch { return $false }
}
if (!(Test-Policy)) {
    New-Item -ItemType Directory -Force -Path (Join-Path $root 'logs') | Out-Null
    $python = Join-Path $root '.venv\Scripts\python.exe'
    $script = Join-Path $root 'deployment\policy_server.py'
    $proc = Start-Process -FilePath $python -ArgumentList @('-u', ('"' + $script + '"')) -WorkingDirectory $root -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $root 'logs\policy-stdout.log') -RedirectStandardError (Join-Path $root 'logs\policy-stderr.log')
    $proc.Id | Set-Content -LiteralPath (Join-Path $root 'logs\policy.pid') -Encoding ascii
    $ready = $false
    for ($i = 0; $i -lt 45; $i++) {
        if (Test-Policy) { $ready = $true; break }
        if ($proc.HasExited) { throw 'Policy service exited. See logs\policy-stderr.log.' }
        Start-Sleep -Milliseconds 500
    }
    if (!$ready) { throw 'Policy service did not become ready. See logs\policy.log.' }
}
Write-Output 'Ironclad model ready (local CPU FP32). F8 auto/pause, F9 one step, F10 pause.'
if (!$NoGame -and !(Get-Process -Name SlayTheSpire2 -ErrorAction SilentlyContinue)) {
    if (!(Test-Path -LiteralPath (Join-Path $game 'mods\AlphaDefectBridge\AlphaDefectBridge.dll'))) { throw 'AlphaDefect Mod is not installed.' }
    # The game window is intentionally visible; only the Python helper is hidden.
    # Steam supplies the app ID and authentication context required by this build.
    Start-Process 'steam://rungameid/2868840'
}
