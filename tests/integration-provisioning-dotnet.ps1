param([string]$BaseUrl = 'http://127.0.0.1:8082')
$ErrorActionPreference = 'Stop'
$values = @{}
Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\.env.dotnet') | ForEach-Object {
    $parts = $_ -split '=', 2
    if ($parts.Count -eq 2) { $values[$parts[0]] = $parts[1] }
}
function Api {
    param([string]$Method, [string]$Path, [string]$Tenant, [object]$Body, [string]$Token)
    $headers = @{ 'X-Tenant-Slug' = $Tenant }
    if ($Token) { $headers.Authorization = "Bearer $Token" }
    $args = @{ Uri = "$BaseUrl$Path"; Method = $Method; Headers = $headers; UseBasicParsing = $true }
    if ($null -ne $Body) { $args.Body = ConvertTo-Json -InputObject $Body -Compress; $args.ContentType = 'application/json' }
    try {
        $response = Invoke-WebRequest @args
        return @{ Status = [int]$response.StatusCode; Data = ($response.Content | ConvertFrom-Json) }
    } catch [System.Net.WebException] {
        if ($null -eq $_.Exception.Response) { throw }
        return @{ Status = [int]$_.Exception.Response.StatusCode; Data = $null }
    }
}
# Provision Tenant C through the operator CLI (idempotent: a rerun keeps the same tenant and admin).
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot '..\scripts\provision-tenant.ps1') -Slug c -AdminEmail 'admin-c@example.local' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Provisioning tenant C failed' }
$values = @{}
Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\.env.dotnet') | ForEach-Object { $parts = $_ -split '=', 2; if ($parts.Count -eq 2) { $values[$parts[0]] = $parts[1] } }
$login = $null
for ($i = 0; $i -lt 20; $i++) {
    $login = Api 'POST' '/api/auth/login' 'c' @{ Email = 'admin-c@example.local'; Password = $values.TENANT_C_ADMIN_PASSWORD } ''
    if ($login.Status -eq 200) { break }
    Start-Sleep -Seconds 1
}
if ($login.Status -ne 200) { throw "Tenant C login failed after catalog refresh: $($login.Status)" }
$tokenC = $login.Data.access_token
$a = Api 'POST' '/api/auth/login' 'a' @{ Email = $values.DEMO_ADMIN_EMAIL; Password = $values.DEMO_ADMIN_PASSWORD } ''
if ($a.Status -ne 200) { throw 'Tenant A login failed' }
$tokenA = $a.Data.access_token
$mismatch = Api 'GET' '/api/students/' 'a' $null $tokenC
if ($mismatch.Status -ne 403) { throw 'Tenant C token accepted for Tenant A' }
$student = Api 'POST' '/api/students/' 'c' @{ StudentNumber = "C-$([Guid]::NewGuid().ToString('N').Substring(0, 12))"; FullName = 'Tenant C Demo Student' } $tokenC
if ($student.Status -ne 201) { throw 'Tenant C cannot create student' }
$cross = Api 'GET' "/api/students/$($student.Data.id)" 'a' $null $tokenA
$own = Api 'GET' "/api/students/$($student.Data.id)" 'c' $null $tokenC
$formula = Api 'POST' '/api/grading/preview' 'c' @{ Attendance = 8; Midterm = 7; Final = 9 } $tokenC
if ($cross.Status -ne 404 -or $own.Status -ne 200 -or $formula.Status -ne 200 -or $formula.Data.total -ne 8.2) {
    throw 'Tenant C data/formula isolation failed'
}
$repeat = & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot '..\scripts\provision-tenant.ps1') -Slug c -AdminEmail admin-c@example.local
if ($LASTEXITCODE -ne 0 -or $repeat -notmatch 'ALREADY_ACTIVE') { throw 'Provisioning retry was not idempotent' }
Write-Output "PASS: Tenant C login and 8.2 formula, A/C isolation, idempotent provisioning, student $($student.Data.id)"
