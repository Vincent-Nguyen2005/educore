param([int]$Count = 8000, [int]$Seconds = 5, [int]$MinInstances = 2, [string]$Screenshot)
# Browser check of the QA-01 panel against a real run for tenant a through the load balancer (start the stack with
# compose.scale.yaml and --scale net-api=2 first). Passwords come from .env.dotnet and are never printed.
$ErrorActionPreference = 'Stop'
$values = @{}
Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\.env.dotnet') | ForEach-Object {
    $pair = $_ -split '=', 2
    if ($pair.Count -eq 2) { $values[$pair[0]] = $pair[1] }
}
dotnet build (Join-Path $PSScriptRoot 'EduCore.LoadTests/EduCore.LoadTests.csproj') -c Release --no-restore -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'load test build failed' }
$env:EDUCORE_ADMIN_EMAIL = $values.DEMO_ADMIN_EMAIL
$env:EDUCORE_ADMIN_PASSWORD = $values.DEMO_ADMIN_PASSWORD
$env:EDUCORE_PANEL_COUNT = "$Count"; $env:EDUCORE_PANEL_SECONDS = "$Seconds"; $env:EDUCORE_PANEL_MIN_INSTANCES = "$MinInstances"
if ($Screenshot) { $env:EDUCORE_PANEL_SCREENSHOT = $Screenshot }
try {
    Push-Location (Join-Path $PSScriptRoot '..\frontend')
    try {
        & node tests/load-demo-panel.mjs
        if ($LASTEXITCODE -ne 0) { throw 'Load demo panel browser test failed' }
    } finally { Pop-Location }
} finally {
    Remove-Item Env:\EDUCORE_ADMIN_EMAIL, Env:\EDUCORE_ADMIN_PASSWORD, Env:\EDUCORE_PANEL_COUNT, Env:\EDUCORE_PANEL_SECONDS, Env:\EDUCORE_PANEL_MIN_INSTANCES, Env:\EDUCORE_PANEL_SCREENSHOT -ErrorAction SilentlyContinue
}
