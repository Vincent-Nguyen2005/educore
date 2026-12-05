param([string]$BaseUrl = 'http://127.0.0.1:8082')
# Integration test for GET /api/me and GET /api/admin/audit on the running local stack.
$ErrorActionPreference = 'Stop'
$secrets = @{}
Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\.env.dotnet') | ForEach-Object {
    $parts = $_ -split '=', 2
    if ($parts.Count -eq 2) { $secrets[$parts[0]] = $parts[1] }
}
function Api {
    param([string]$Method, [string]$Path, [string]$Tenant, [object]$Body, [string]$Token)
    $headers = @{ 'X-Tenant-Slug' = $Tenant }
    if ($Token) { $headers.Authorization = "Bearer $Token" }
    $request = @{ Uri = "$BaseUrl$Path"; Method = $Method; Headers = $headers; UseBasicParsing = $true }
    if ($null -ne $Body) { $request.Body = ConvertTo-Json -InputObject $Body -Compress; $request.ContentType = 'application/json' }
    try {
        $response = Invoke-WebRequest @request
        $data = if ($response.Content) { $response.Content | ConvertFrom-Json } else { $null }
        return @{ Status = [int]$response.StatusCode; Data = $data; AuditId = $response.Headers['X-Audit-Id'] }
    } catch [System.Net.WebException] {
        if ($null -eq $_.Exception.Response) { throw }
        return @{ Status = [int]$_.Exception.Response.StatusCode; Data = $null; AuditId = $null }
    }
}
$checks = New-Object System.Collections.Generic.List[string]
function Check([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "FAIL: $Message" }
    $checks.Add($Message)
}
$tenantA = '11111111-1111-4111-8111-111111111111'
$tenantB = '22222222-2222-4222-8222-222222222222'

Check ((Api 'GET' '/api/me' 'a' $null '').Status -eq 401) 'anonymous /api/me -> 401'
Check ((Api 'GET' '/api/admin/audit' 'a' $null '').Status -eq 401) 'anonymous /api/admin/audit -> 401'

$login = @{ email = $secrets.DEMO_ADMIN_EMAIL; password = $secrets.DEMO_ADMIN_PASSWORD }
$a = Api 'POST' '/api/auth/login' 'a' $login ''
$b = Api 'POST' '/api/auth/login' 'b' $login ''
Check ($a.Status -eq 200 -and $b.Status -eq 200) 'TenantAdmin A and B log in'
Check ([long]$a.AuditId -gt 0) 'admin login writes an audit row'
$aToken = $a.Data.access_token; $bToken = $b.Data.access_token

$meA = Api 'GET' '/api/me' 'a' $null $aToken
Check ($meA.Status -eq 200 -and $meA.Data.tenantId -eq $tenantA -and $meA.Data.tenantCode -eq 'a' -and $meA.Data.role -eq 'TenantAdmin' -and
    $meA.Data.email -eq $secrets.DEMO_ADMIN_EMAIL.ToLowerInvariant() -and $meA.Data.tenantName) '/api/me returns A identity, role and tenant from the token'
Check (([DateTimeOffset]$meA.Data.tokenExpiresAt) -gt [DateTimeOffset]::UtcNow) '/api/me tokenExpiresAt is in the future'
$meB = Api 'GET' '/api/me' 'b' $null $bToken
Check ($meB.Status -eq 200 -and $meB.Data.tenantId -eq $tenantB -and $meB.Data.tenantName -ne $meA.Data.tenantName) '/api/me returns B tenant for B token'

Check ((Api 'GET' '/api/me' 'b' $null $aToken).Status -eq 403) 'token A + header B on /api/me -> 403'
Check ((Api 'GET' '/api/admin/audit' 'b' $null $aToken).Status -eq 403) 'token A + header B on /api/admin/audit -> 403'

$number = "AUDIT-$([Guid]::NewGuid().ToString('N').Substring(0, 10))"
$created = Api 'POST' '/api/students/' 'a' @{ studentNumber = $number; fullName = 'Audit integration' } $aToken
Check ($created.Status -eq 201 -and [long]$created.AuditId -gt 0) 'student create returns X-Audit-Id'
$updated = Api 'PUT' "/api/students/$($created.Data.id)" 'a' @{ studentNumber = $number; fullName = 'Audit integration 2' } $aToken
Check ($updated.Status -eq 204 -and [long]$updated.AuditId -gt [long]$created.AuditId) 'student update returns a newer X-Audit-Id'

$auditA = Api 'GET' '/api/admin/audit?take=50' 'a' $null $aToken
$auditB = Api 'GET' '/api/admin/audit?take=200' 'b' $null $bToken
$rowsA = @($auditA.Data); $rowsB = @($auditB.Data)
Check ($auditA.Status -eq 200 -and $rowsA.Count -ge 3 -and $rowsA.Count -le 50) 'TenantAdmin A reads audit with take=50'
Check (@($rowsA | Where-Object { $_.tenantId -ne $tenantA }).Count -eq 0) 'every audit row returned to A belongs to A'
$createRow = $rowsA | Where-Object { [long]$_.id -eq [long]$created.AuditId }
Check ($null -ne $createRow -and $createRow.action -eq 'student.create' -and $createRow.target -eq "student:$number" -and $createRow.actorEmail) 'A audit contains the student.create row with actor'
$updateRow = $rowsA | Where-Object { [long]$_.id -eq [long]$updated.AuditId }
Check ($null -ne $updateRow -and ($updateRow.payload | ConvertFrom-Json).before.fullName -eq 'Audit integration') 'A audit update row keeps the old value'
Check (@($rowsB | Where-Object { $_.tenantId -ne $tenantB -or [long]$_.id -eq [long]$created.AuditId -or $_.target -eq "student:$number" }).Count -eq 0) 'TenantAdmin B never sees A audit rows'

# Student role: authenticated but not TenantAdmin.
$studentNumber = "AUDIT-STU-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
$student = Api 'POST' '/api/students/' 'a' @{ studentNumber = $studentNumber; fullName = 'Audit student role' } $aToken
$studentEmail = "$($studentNumber.ToLowerInvariant())@example.test"
$studentPassword = "Stu-$([Guid]::NewGuid().ToString('N'))"
$account = Api 'POST' '/api/student-accounts/' 'a' @{ studentId = $student.Data.id; email = $studentEmail; password = $studentPassword } $aToken
Check ($account.Status -eq 201) 'student account created'
$studentLogin = Api 'POST' '/api/auth/login' 'a' @{ email = $studentEmail; password = $studentPassword } ''
Check ($studentLogin.Status -eq 200 -and $studentLogin.Data.role -eq 'Student') 'student logs in'
Check ((Api 'GET' '/api/admin/audit' 'a' $null $studentLogin.Data.access_token).Status -eq 403) 'Student /api/admin/audit -> 403'
$meStudent = Api 'GET' '/api/me' 'a' $null $studentLogin.Data.access_token
Check ($meStudent.Status -eq 200 -and $meStudent.Data.role -eq 'Student' -and $meStudent.Data.tenantId -eq $tenantA) 'Student /api/me shows own identity only'

$deleted = Api 'DELETE' "/api/students/$($created.Data.id)" 'a' $null $aToken
Check ($deleted.Status -eq 204 -and [long]$deleted.AuditId -gt 0) 'student delete is audited'

$checks | ForEach-Object { "  ok  $_" }
"PASS: $($checks.Count) admin identity/audit assertions"
