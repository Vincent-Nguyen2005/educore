param([string]$ScreenshotDir = '', [string]$Flow = 'learning-flow')
$ErrorActionPreference = 'Stop'
$values = @{}
Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\.env.dotnet') | ForEach-Object { $p = $_ -split '=', 2; if ($p.Count -eq 2) { $values[$p[0]] = $p[1] } }
$env:EDUCORE_ADMIN_EMAIL = $values.DEMO_ADMIN_EMAIL
$env:EDUCORE_ADMIN_PASSWORD = $values.DEMO_ADMIN_PASSWORD
$env:EDUCORE_STUDENT_PASSWORD = $values.DEMO_STUDENT_PASSWORD
if ($ScreenshotDir) { $env:EDUCORE_SCREENSHOT_DIR = (Resolve-Path $ScreenshotDir).Path }
try {
    Push-Location (Join-Path $PSScriptRoot '..\frontend')
    try { & node "tests/$Flow.mjs"; if ($LASTEXITCODE -ne 0) { throw "Browser flow $Flow failed" } } finally { Pop-Location }
} finally { Remove-Item Env:\EDUCORE_ADMIN_EMAIL, Env:\EDUCORE_ADMIN_PASSWORD, Env:\EDUCORE_STUDENT_PASSWORD, Env:\EDUCORE_SCREENSHOT_DIR -ErrorAction SilentlyContinue }
