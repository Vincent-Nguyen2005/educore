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
    dotnet publish src/EduCore.PlagiarismMock/EduCore.PlagiarismMock.csproj -c Release --no-restore -o deploy/plagiarism-mock
    if ($LASTEXITCODE -ne 0) { throw 'plagiarism mock publish failed' }
    # Built with plain docker build (compose bake asks for extra fs entitlements for this Dockerfile on Windows).
    docker build -q -f src/EduCore.PlagiarismMock/Dockerfile.local -t educore-plagiarism-mock:local . | Out-Null
    foreach ($svc in @(@('EduCore.AttendancePlugin', 'attendance-plugin'), @('EduCore.MockIdp', 'mock-idp'))) {
        dotnet publish "src/$($svc[0])/$($svc[0]).csproj" -c Release --no-restore -o "deploy/$($svc[1])"
        if ($LASTEXITCODE -ne 0) { throw "$($svc[0]) publish failed" }
        docker build -q -f "src/$($svc[0])/Dockerfile.local" -t "educore-$($svc[1]):local" . | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "$($svc[0]) image build failed" }
    }
    Push-Location frontend
    try {
        npm.cmd run build
        if ($LASTEXITCODE -ne 0) { throw 'frontend build failed' }
    } finally { Pop-Location }
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml build net-api net-web net-notification-plugin
    if ($LASTEXITCODE -ne 0) { throw 'docker compose build failed' }
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml up --no-build -d net-api net-worker net-publisher net-notification-plugin plagiarism-mock attendance-plugin mock-idp net-web net-redis net-rabbit
    if ($LASTEXITCODE -ne 0) { throw 'docker compose failed' }
    & (Join-Path $PSScriptRoot 'register-plugin.ps1') -Manifest src/EduCore.AttendancePlugin/manifest.json
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml ps
} finally { Pop-Location }
