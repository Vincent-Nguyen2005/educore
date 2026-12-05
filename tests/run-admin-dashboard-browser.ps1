$ErrorActionPreference = 'Stop'
$values = @{}
Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\.env.dotnet') | ForEach-Object {
    $pair = $_ -split '=', 2
    if ($pair.Count -eq 2) { $values[$pair[0]] = $pair[1] }
}
$env:EDUCORE_ADMIN_EMAIL = $values.DEMO_ADMIN_EMAIL
$env:EDUCORE_ADMIN_PASSWORD = $values.DEMO_ADMIN_PASSWORD
try {
    Push-Location (Join-Path $PSScriptRoot '..\frontend')
    try {
        & node tests/admin-dashboard.mjs
        if ($LASTEXITCODE -ne 0) { throw 'Admin dashboard browser test failed' }
    } finally { Pop-Location }
} finally {
    Remove-Item Env:\EDUCORE_ADMIN_EMAIL, Env:\EDUCORE_ADMIN_PASSWORD -ErrorAction SilentlyContinue
}
