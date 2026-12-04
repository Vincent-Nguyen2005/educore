$ErrorActionPreference = 'Stop'
$envPath = Join-Path $PSScriptRoot '..\.env.dotnet'
if (-not (Test-Path -LiteralPath $envPath)) { throw 'Create .env.dotnet from .env.dotnet.example first' }
$line = Get-Content -LiteralPath $envPath | Where-Object { $_ -match '^APP_DB_PASSWORD=' } | Select-Object -First 1
if (-not $line) { throw 'APP_DB_PASSWORD is missing in .env.dotnet' }
$env:EDUCORE_RLS_TEST_PASSWORD = ($line -split '=', 2)[1]
try {
    dotnet run --project (Join-Path $PSScriptRoot 'EduCore.RlsTests\EduCore.RlsTests.csproj') --no-restore
    if ($LASTEXITCODE -ne 0) { throw "RLS test failed with exit code $LASTEXITCODE" }
} finally {
    Remove-Item Env:\EDUCORE_RLS_TEST_PASSWORD -ErrorAction SilentlyContinue
}
