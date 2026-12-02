$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
Get-Content -LiteralPath (Join-Path $repo '.env.dotnet') | ForEach-Object {
    $parts = $_ -split '=', 2
    [Environment]::SetEnvironmentVariable($parts[0], $parts[1], 'Process')
}
$env:ConnectionStrings__EduCore = "Host=127.0.0.1;Port=5434;Database=educore_net;Username=educore_app;Password=$env:APP_DB_PASSWORD"
$env:Jwt__Key = $env:JWT_KEY
$env:Jwt__Issuer = 'EduCore.Local'
$env:Jwt__Audience = 'EduCore.Frontend'
$env:Tenants__a__Id = '11111111-1111-4111-8111-111111111111'
$env:Tenants__b__Id = '22222222-2222-4222-8222-222222222222'
$env:DemoSeed__AdminEmail = $env:DEMO_ADMIN_EMAIL
$env:DemoSeed__AdminPassword = $env:DEMO_ADMIN_PASSWORD
$env:ASPNETCORE_URLS = 'http://127.0.0.1:8082'
$env:Logging__LogLevel__Default = 'Warning'
& dotnet (Join-Path $repo 'src/EduCore.Api/bin/Debug/net10.0/EduCore.Api.dll')
