param([int]$Students = 200, [int]$Seconds = 150, [string]$Schedule = 'api@30,worker@60,redis@90', [string]$BaseUrl = 'http://127.0.0.1:8082')
# P3 reliability: 200 virtual students answer 1 question/s (client model: local save every answer, server sync every 5 s,
# idempotent submit with receipt lookup). The API, then the worker, then Redis are restarted with `docker restart` while
# the run is in progress. Writes results/reliability-*.json. Criteria: <= 30 s of work lost, 0 receipts lost.
# Uses the isolated `loadtest` tenant (never a production stack) and deletes its rows afterwards.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$values = @{}
Get-Content -LiteralPath (Join-Path $root '.env.dotnet') | ForEach-Object { $p = $_ -split '=', 2; if ($p.Count -eq 2) { $values[$p[0]] = $p[1] } }
$env:EDUCORE_LOAD_DB_PASSWORD = $values.POSTGRES_ADMIN_PASSWORD
$env:EDUCORE_LOAD_JWT_KEY = $values.JWT_KEY
$env:EDUCORE_LOAD_BASE_URL = $BaseUrl
try {
    dotnet build (Join-Path $root 'tests/EduCore.LoadTests/EduCore.LoadTests.csproj') -c Release --no-restore -v q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'load test build failed' }
    dotnet run --project (Join-Path $root 'tests/EduCore.LoadTests/EduCore.LoadTests.csproj') -c Release --no-build -- reliability $Students $Seconds $Schedule
    if ($LASTEXITCODE -ne 0) { throw "Reliability criteria not met (exit $LASTEXITCODE); see results/reliability-*.json" }
    Write-Output 'PASS: reliability restart run met the criteria'
} finally {
    Remove-Item Env:\EDUCORE_LOAD_DB_PASSWORD, Env:\EDUCORE_LOAD_JWT_KEY, Env:\EDUCORE_LOAD_BASE_URL -ErrorAction SilentlyContinue
}
