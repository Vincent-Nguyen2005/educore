$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Push-Location $root
try {
    if (-not (Test-Path '.env.dotnet')) { throw 'Create .env.dotnet from .env.dotnet.example first.' }
    dotnet publish src/EduCore.Api/EduCore.Api.csproj -c Release --no-restore -o deploy/net-api
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
    Push-Location frontend
    try {
        npm.cmd run build
        if ($LASTEXITCODE -ne 0) { throw 'frontend build failed' }
    } finally { Pop-Location }
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml up --build -d net-api net-web
    if ($LASTEXITCODE -ne 0) { throw 'docker compose failed' }
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml ps
} finally { Pop-Location }
