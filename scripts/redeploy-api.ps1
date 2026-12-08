# Rebuild the API image from the current source and restart API, worker and publisher (local stack only).
param([string[]]$Services = @('net-api','net-worker','net-publisher'))
$ErrorActionPreference = 'Continue'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Push-Location $root
try {
    dotnet publish src/EduCore.Api/EduCore.Api.csproj -c Release --no-restore -o deploy/net-api | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml build net-api | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'image build failed' }
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml up -d --no-build @Services 2>$null | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'compose up failed' }
    for ($i = 0; $i -lt 60; $i++) {
        try { if ((Invoke-WebRequest -UseBasicParsing http://127.0.0.1:8082/health/ready -TimeoutSec 2).StatusCode -eq 200) { 'API ready'; break } } catch { Start-Sleep 1 }
    }
} finally { Pop-Location }
