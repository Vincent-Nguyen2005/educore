param([int]$Count = 100, [int]$Seconds = 10, [ValidateSet('a','b')][string]$Tenant = 'a', [switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$envPath = Join-Path $PSScriptRoot '..\.env.dotnet'
$values = @{}
Get-Content -LiteralPath $envPath | ForEach-Object {
    $parts = $_ -split '=', 2
    if ($parts.Count -eq 2) { $values[$parts[0]] = $parts[1] }
}
$env:EDUCORE_LOAD_DB_PASSWORD = $values.POSTGRES_ADMIN_PASSWORD
$env:EDUCORE_LOAD_JWT_KEY = $values.JWT_KEY
try {
    $runArgs = @('run')
    if ($NoBuild) { $runArgs += '--no-build' }
    $runArgs += @('--project', (Join-Path $PSScriptRoot 'EduCore.LoadTests\EduCore.LoadTests.csproj'), '--', $Count, $Seconds, $Tenant)
    dotnet @runArgs
    if ($LASTEXITCODE -ne 0) { throw "Load test failed with exit code $LASTEXITCODE" }
} finally {
    Remove-Item Env:\EDUCORE_LOAD_DB_PASSWORD -ErrorAction SilentlyContinue
    Remove-Item Env:\EDUCORE_LOAD_JWT_KEY -ErrorAction SilentlyContinue
}
