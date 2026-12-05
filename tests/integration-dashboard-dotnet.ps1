$ErrorActionPreference = 'Stop'
$base = 'http://127.0.0.1:8082'
$values = @{}
Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\.env.dotnet') | ForEach-Object {
    $pair = $_ -split '=', 2
    if ($pair.Count -eq 2) { $values[$pair[0]] = $pair[1] }
}
function Login($tenant) {
    Invoke-RestMethod -Method Post -Uri "$base/api/auth/login" -Headers @{ 'X-Tenant-Slug' = $tenant } `
        -ContentType 'application/json' -Body (@{ email = $values.DEMO_ADMIN_EMAIL; password = $values.DEMO_ADMIN_PASSWORD } | ConvertTo-Json)
}
function Snapshot($tenant, $token) {
    Invoke-RestMethod -Uri "$base/api/admin/dashboard" -Headers @{ 'X-Tenant-Slug' = $tenant; Authorization = "Bearer $token" }
}
$adminA = Login 'a'
$adminB = Login 'b'
$beforeA = Snapshot 'a' $adminA.access_token
$beforeB = Snapshot 'b' $adminB.access_token
if ($beforeA.tenantId -eq $beforeB.tenantId) { throw 'Dashboard tenant IDs are equal' }
$headersA = @{ 'X-Tenant-Slug' = 'a'; Authorization = "Bearer $($adminA.access_token)" }
$created = $null
try {
    $number = "DASH-$([Guid]::NewGuid().ToString('N').Substring(0, 12))"
    $created = Invoke-RestMethod -Method Post -Uri "$base/api/students/" -Headers $headersA -ContentType 'application/json' `
        -Body (@{ studentNumber = $number; fullName = 'Dashboard verification' } | ConvertTo-Json)
    $afterA = Snapshot 'a' $adminA.access_token
    $afterB = Snapshot 'b' $adminB.access_token
    if ($afterA.students -ne $beforeA.students + 1 -or $afterB.students -ne $beforeB.students) {
        throw 'Dashboard live count or tenant isolation failed'
    }
    try {
        $null = Snapshot 'b' $adminA.access_token
        throw 'Tenant A token was accepted for Tenant B'
    } catch [System.Net.WebException] {
        if ([int]$_.Exception.Response.StatusCode -ne 403) { throw }
    }
    try {
        $null = Invoke-WebRequest -UseBasicParsing -Uri "$base/api/admin/dashboard" -Headers @{ 'X-Tenant-Slug' = 'a' }
        throw 'Anonymous user reached admin dashboard'
    } catch [System.Net.WebException] {
        if ([int]$_.Exception.Response.StatusCode -ne 401) { throw }
    }
    Write-Output "PASS: Tenant A students $($beforeA.students) -> $($afterA.students); Tenant B unchanged $($afterB.students); cross-tenant 403; anonymous 401."
} finally {
    if ($created) { Invoke-RestMethod -Method Delete -Uri "$base/api/students/$($created.id)" -Headers $headersA | Out-Null }
}
