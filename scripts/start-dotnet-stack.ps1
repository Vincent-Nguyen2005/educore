$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Push-Location $root
try {
    if (-not (Test-Path '.env.dotnet')) { throw 'Create .env.dotnet from .env.dotnet.example first.' }
    & (Join-Path $PSScriptRoot 'apply-dotnet-migrations.ps1')
    dotnet publish src/EduCore.Api/EduCore.Api.csproj -c Release --no-restore -o deploy/net-api
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
    dotnet publish src/EduCore.NotificationPlugin/EduCore.NotificationPlugin.csproj -c Release --no-restore -o deploy/notification-plugin
    if ($LASTEXITCODE -ne 0) { throw 'notification plugin publish failed' }
    Push-Location frontend
    try {
        npm.cmd run build
        if ($LASTEXITCODE -ne 0) { throw 'frontend build failed' }
    } finally { Pop-Location }
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml build net-api net-web net-notification-plugin
    if ($LASTEXITCODE -ne 0) { throw 'docker compose build failed' }
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml up --no-build -d net-api net-worker net-publisher net-notification-plugin net-web net-redis net-rabbit
    if ($LASTEXITCODE -ne 0) { throw 'docker compose failed' }
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml ps
} finally { Pop-Location }
