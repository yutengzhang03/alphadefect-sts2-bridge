param([switch]$NoGame, [string]$GameDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'common.ps1')
$game = Get-GameDirectory -GameDir $GameDir -ProjectRoot $root
$release = Get-Content -LiteralPath (Join-Path $game 'release_info.json') -Raw | ConvertFrom-Json
if ($release.version -ne 'v0.114.0') { throw "Game version changed to $($release.version); this Mod needs compatibility verification." }
function Test-Policy {
    try {
        $h = Invoke-RestMethod -Uri 'http://127.0.0.1:18740/health' -TimeoutSec 2
        $required = @('IRONCLAD', 'SILENT', 'DEFECT', 'REGENT', 'NECROBINDER', 'FOOL')
        $missing = @($required | Where-Object { $_ -notin $h.supported_characters -or $_ -notin $h.available_characters })
        return ($h.ready -and $h.service -eq 'alphadefect-policy' -and $h.protocol_version -ge 2 -and $h.all_models_verified -and $missing.Count -eq 0)
    } catch { return $false }
}
function Test-ProjectPolicyProcess {
    param($Process, [string]$PythonPath, [string]$ScriptPath)
    if ($null -eq $Process -or $Process.ExecutablePath -ine $PythonPath) { return $false }
    $exe = [regex]::Escape($PythonPath)
    $file = [regex]::Escape($ScriptPath)
    # Match an actual script invocation, not another Python program mentioning its path.
    $command = '^\s*(?:"' + $exe + '"|' + $exe + ')\s+(?:-u\s+)?(?:"' + $file + '"|' + $file + ')(?:\s|$)'
    return $Process.CommandLine -imatch $command
}
if (!(Test-Policy)) {
    $python = Join-Path $root '.venv\Scripts\python.exe'
    $script = Join-Path $root 'deployment\policy_server.py'
    $listeners = @(Get-NetTCPConnection -LocalPort 18740 -State Listen -ErrorAction SilentlyContinue)
    if ($listeners.Count -gt 0) {
        $owners = @($listeners.OwningProcess | Select-Object -Unique)
        if ($owners.Count -ne 1) { throw 'Port 18740 has multiple owners. Close the conflicting service, then rerun this launcher.' }
        $ownerId = [int]$owners[0]
        $existing = Get-CimInstance Win32_Process -Filter "ProcessId = $ownerId" -ErrorAction Stop
        if (!(Test-ProjectPolicyProcess -Process $existing -PythonPath $python -ScriptPath $script)) {
            throw "Port 18740 is occupied by an incompatible service (PID $ownerId) that is not this project's policy server. Close it manually or use its own launcher; no process was stopped."
        }
        Write-Output "Restarting this project's outdated policy service (PID $ownerId)."
        Stop-Process -Id $ownerId -ErrorAction Stop
        for ($i = 0; $i -lt 20; $i++) {
            $listeners = @(Get-NetTCPConnection -LocalPort 18740 -State Listen -ErrorAction SilentlyContinue)
            if ($listeners.Count -eq 0) { break }
            Start-Sleep -Milliseconds 100
        }
        if ($listeners.Count -gt 0) { throw 'Port 18740 is still occupied after stopping the old policy service. Wait briefly and rerun this launcher.' }
    }
    New-Item -ItemType Directory -Force -Path (Join-Path $root 'logs') | Out-Null
    $proc = Start-Process -FilePath $python -ArgumentList @('-u', ('"' + $script + '"')) -WorkingDirectory $root -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $root 'logs\policy-stdout.log') -RedirectStandardError (Join-Path $root 'logs\policy-stderr.log')
    $ready = $false
    for ($i = 0; $i -lt 45; $i++) {
        if (Test-Policy) { $ready = $true; break }
        if ($proc.HasExited) { throw 'Policy service exited. See logs\policy-stderr.log.' }
        Start-Sleep -Milliseconds 500
    }
    if (!$ready) { throw 'Policy service did not become ready. See logs\policy.log.' }
    $proc.Id | Set-Content -LiteralPath (Join-Path $root 'logs\policy.pid') -Encoding ascii
}
Write-Output 'All six AlphaDefect models ready (local CPU FP32). F8 auto/pause, F9 one step, F10 pause.'
if (!$NoGame -and !(Get-Process -Name SlayTheSpire2 -ErrorAction SilentlyContinue)) {
    if (!(Test-Path -LiteralPath (Join-Path $game 'mods\AlphaDefectBridge\AlphaDefectBridge.dll'))) { throw 'AlphaDefect Mod is not installed.' }
    # The game window is intentionally visible; only the Python helper is hidden.
    # Steam supplies the app ID and authentication context required by this build.
    Start-Process 'steam://rungameid/2868840'
}
