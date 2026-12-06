# P3: browser autosave lag while a student answers continuously (local save per answer, server lag <= 15 s).
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$env:EDUCORE_BROWSER_FIXTURE = & (Join-Path $PSScriptRoot 'setup-browser-exam.ps1')
try {
    Push-Location (Join-Path $root 'frontend')
    try {
        $raw = & node tests/autosave-lag.mjs
        if ($LASTEXITCODE -ne 0) { throw 'Autosave lag browser test failed' }
    } finally { Pop-Location }
} finally { Remove-Item Env:\EDUCORE_BROWSER_FIXTURE -ErrorAction SilentlyContinue }
$raw
$raw | Select-Object -First 1 | Set-Content -LiteralPath (Join-Path $root "results/p3-autosave-lag-$(Get-Date -Format 'yyyyMMdd-HHmmss').json")
