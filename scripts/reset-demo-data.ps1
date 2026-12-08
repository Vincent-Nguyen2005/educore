<#
  Idempotent demo reset for tenants a and b (Vietnamese sample data), plus the isolated load-test tenants.
  - Applies pending migrations, provisions tenants `loadtest` / `loadtest2` (load and noisy-neighbour runs write there).
  - Deletes all tenant data of a and b except TenantAdmin accounts and the append-only admin audit trail,
    then seeds: HK1 2026-2027, 3 courses, 3 lecturers, 2 class sections, 30 students, an open 10-question exam,
    a closed exam with scores, grading formula v1 (A 20/30/50, B 10/30/60).
  - Runs as educore_app with app.tenant_id set (FORCE RLS applies). Passwords live only in .env.dotnet (gitignored).
#>
param([switch]$SkipLoadTenants)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$envPath = Join-Path $root '.env.dotnet'
if (-not (Test-Path -LiteralPath $envPath)) { throw 'Create .env.dotnet first' }
$values = @{}
Get-Content -LiteralPath $envPath | ForEach-Object { $p = $_ -split '=', 2; if ($p.Count -eq 2) { $values[$p[0]] = $p[1] } }
function New-DemoPassword([string]$prefix) {
    $chars = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'.ToCharArray()
    $bytes = New-Object byte[] 16
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    return $prefix + (-join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] }))
}
foreach ($pair in @(@('DEMO_LECTURER_PASSWORD', 'Gv-'), @('DEMO_STUDENT_PASSWORD', 'Sv-'))) {
    if (-not $values.ContainsKey($pair[0])) {
        $values[$pair[0]] = New-DemoPassword $pair[1]
        Add-Content -LiteralPath $envPath -Value "$($pair[0])=$($values[$pair[0]])"
    }
}
if (-not $values.ContainsKey('ATTENDANCE_PLUGIN_KEY')) {
    # Master key of the QR attendance plugin (per-tenant HMAC keys are derived from it); >= 32 chars.
    $values.ATTENDANCE_PLUGIN_KEY = (New-DemoPassword 'Ak-') + (New-DemoPassword '') + (New-DemoPassword '')
    Add-Content -LiteralPath $envPath -Value "ATTENDANCE_PLUGIN_KEY=$($values.ATTENDANCE_PLUGIN_KEY)"
}
& (Join-Path $PSScriptRoot 'apply-dotnet-migrations.ps1')
if (-not $SkipLoadTenants) {
    foreach ($slug in @('loadtest', 'loadtest2')) {
        & (Join-Path $PSScriptRoot 'provision-tenant.ps1') -Slug $slug -AdminEmail $values.DEMO_ADMIN_EMAIL
    }
}
$env:EDUCORE_SEED_DB_PASSWORD = $values.APP_DB_PASSWORD
$env:EDUCORE_SEED_LECTURER_PASSWORD = $values.DEMO_LECTURER_PASSWORD
$env:EDUCORE_SEED_STUDENT_PASSWORD = $values.DEMO_STUDENT_PASSWORD
Push-Location $root
try {
    dotnet run --project src/EduCore.Provisioning/EduCore.Provisioning.csproj -- --reset-demo a b
    if ($LASTEXITCODE -ne 0) { throw "Demo reset failed with exit code $LASTEXITCODE" }
} finally {
    Pop-Location
    Remove-Item Env:\EDUCORE_SEED_DB_PASSWORD, Env:\EDUCORE_SEED_LECTURER_PASSWORD, Env:\EDUCORE_SEED_STUDENT_PASSWORD -ErrorAction SilentlyContinue
}
