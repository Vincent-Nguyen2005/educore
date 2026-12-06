# Operator: validate a plugin manifest and register it in the runtime plugin catalog (no core redeploy).
param([Parameter(Mandatory)][string]$Manifest)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$values = @{}
Get-Content -LiteralPath (Join-Path $root '.env.dotnet') | ForEach-Object { $p = $_ -split '=', 2; if ($p.Count -eq 2) { $values[$p[0]] = $p[1] } }
$env:EDUCORE_PROVISION_DB_PASSWORD = $values.POSTGRES_ADMIN_PASSWORD
try {
    dotnet run --project (Join-Path $root 'src/EduCore.Provisioning/EduCore.Provisioning.csproj') -- --register-plugin (Resolve-Path $Manifest).Path
    if ($LASTEXITCODE -ne 0) { throw "Plugin registration rejected (exit $LASTEXITCODE)" }
} finally { Remove-Item Env:\EDUCORE_PROVISION_DB_PASSWORD -ErrorAction SilentlyContinue }
