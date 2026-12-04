param([Parameter(Mandatory)][string]$Slug, [Parameter(Mandatory)][string]$AdminEmail)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$envPath = Join-Path $root '.env.dotnet'
if (-not (Test-Path -LiteralPath $envPath)) { throw 'Create .env.dotnet first' }
$values = @{}
Get-Content -LiteralPath $envPath | ForEach-Object {
    $parts = $_ -split '=', 2
    if ($parts.Count -eq 2) { $values[$parts[0]] = $parts[1] }
}
$key = "TENANT_$($Slug.ToUpperInvariant())_ADMIN_PASSWORD"
if (-not $values.ContainsKey($key)) {
    $bytes = New-Object byte[] 24
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $values[$key] = [System.BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
    Add-Content -LiteralPath $envPath -Value "$key=$($values[$key])"
}
$env:EDUCORE_PROVISION_DB_PASSWORD = $values.POSTGRES_ADMIN_PASSWORD
$env:EDUCORE_PROVISION_ADMIN_PASSWORD = $values[$key]
try {
    Push-Location $root
    try {
        dotnet run --project src/EduCore.Provisioning/EduCore.Provisioning.csproj -- $Slug $AdminEmail
        if ($LASTEXITCODE -ne 0) { throw "Provisioning failed with exit code $LASTEXITCODE" }
    } finally { Pop-Location }
} finally {
    Remove-Item Env:\EDUCORE_PROVISION_DB_PASSWORD -ErrorAction SilentlyContinue
    Remove-Item Env:\EDUCORE_PROVISION_ADMIN_PASSWORD -ErrorAction SilentlyContinue
}
