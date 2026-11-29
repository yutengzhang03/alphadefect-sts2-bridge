param([string]$Destination)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$commit = '51b6ccba61d181740a040be0d76874a8f72ad544'
$repository = 'https://github.com/hmty-CHEN/AlphaDefect-Public.git'
$patch = Join-Path $PSScriptRoot 'patches\virtualfs-user-dir.patch'
$patchedFile = 'game-v0.114.0/engine/Sts2Headless/VirtualFs.cs'
if (!$Destination) { $Destination = Join-Path $root 'AlphaDefect-Public' }
$Destination = [System.IO.Path]::GetFullPath($Destination)
if (!(Get-Command git -ErrorAction SilentlyContinue)) { throw 'Git is required.' }
if (!(Test-Path -LiteralPath $patch -PathType Leaf)) { throw "Missing patch: $patch" }

function Invoke-Git {
    param([string[]]$Arguments)
    & git @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed (exit $LASTEXITCODE): $($Arguments -join ' ')" }
}

function Assert-Checkout {
    $top = (Invoke-Git -Arguments @('-C', $Destination, 'rev-parse', '--show-toplevel')).Trim()
    if (![string]::Equals([System.IO.Path]::GetFullPath($top).TrimEnd('\', '/'),
            $Destination.TrimEnd('\', '/'), [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'Destination is not the root of its own Git checkout; no files were changed.'
    }
    $head = (Invoke-Git -Arguments @('-C', $Destination, 'rev-parse', 'HEAD')).Trim()
    if ($head -ne $commit) {
        throw "Existing checkout is at $head, expected $commit. Use a separate destination; it will not be reset."
    }
    $status = @(Invoke-Git -Arguments @('-C', $Destination, 'status', '--porcelain=v1', '--untracked-files=all'))
    if ($status.Count -eq 0) { return }
    if ($status.Count -ne 1 -or $status[0] -ne " M $patchedFile") {
        throw 'Existing checkout contains staged, unrelated, or untracked changes. Preserve them and use a separate destination.'
    }
    $actual = @(Invoke-Git -Arguments @('-C', $Destination, 'diff', '--no-ext-diff', '--no-color', '--binary', '--', $patchedFile)) -join "`n"
    $expected = [System.IO.File]::ReadAllText($patch).Replace("`r`n", "`n").TrimEnd()
    if ($actual.Replace("`r`n", "`n").TrimEnd() -cne $expected) {
        throw 'VirtualFs.cs has changes beyond the exact bundled patch. No files were changed.'
    }
}

if (Test-Path -LiteralPath $Destination) {
    Assert-Checkout
} else {
    # Upstream contains a Windows-invalid colon in a historical data filename.
    # Configure sparse checkout before any worktree is populated.
    Invoke-Git -Arguments @('clone', '--no-checkout', '--filter=blob:none', $repository, $Destination)
    Invoke-Git -Arguments @('-C', $Destination, 'cat-file', '-e', "$commit^{commit}")
    Invoke-Git -Arguments @('-C', $Destination, 'sparse-checkout', 'set', '--no-cone',
        '/*', '!/data/', '!/results/', '!/paper/', '!/zh/', '!/rust-engine/', '!/game-v0.111.0/')
    # Git for Windows also validates excluded index entries. Disable that check
    # for this command only; the incompatible data directory stays excluded.
    Invoke-Git -Arguments @('-C', $Destination, '-c', 'core.protectNTFS=false', 'checkout', '--detach', $commit)
    Assert-Checkout
}

& git -C $Destination apply --reverse --check $patch 2>$null
if ($LASTEXITCODE -eq 0) {
    Write-Output "Upstream already prepared at $commit (bundled patch present)."
    return
}
& git -C $Destination apply --check $patch
if ($LASTEXITCODE -ne 0) { throw 'Bundled patch does not apply cleanly; checkout was not modified.' }
Invoke-Git -Arguments @('-C', $Destination, 'apply', $patch)
Assert-Checkout
Write-Output "Prepared $Destination at $commit with project-local headless user data support."
