param([string]$BaseUrl = 'http://127.0.0.1:8082')
$ErrorActionPreference = 'Stop'
$secrets = @{}
Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\.env.dotnet') | ForEach-Object {
    $parts = $_ -split '=', 2
    $secrets[$parts[0]] = $parts[1]
}

function Invoke-Api {
    param([string]$Method, [string]$Path, [string]$Tenant, [object]$Body, [string]$Token)
    $headers = @{ 'X-Tenant-Slug' = $Tenant }
    if ($Token) { $headers.Authorization = "Bearer $Token" }
    $args = @{ Uri = "$BaseUrl$Path"; Method = $Method; Headers = $headers; UseBasicParsing = $true }
    if ($null -ne $Body) {
        $args.Body = ConvertTo-Json -InputObject $Body -Compress
        $args.ContentType = 'application/json'
    }
    try {
        $response = Invoke-WebRequest @args
        return @{ Status = [int]$response.StatusCode; Data = ($response.Content | ConvertFrom-Json) }
    } catch [System.Net.WebException] {
        $response = $_.Exception.Response
        if ($null -eq $response) { throw }
        return @{ Status = [int]$response.StatusCode; Data = $null }
    }
}

$loginBody = @{ Email = $secrets.DEMO_ADMIN_EMAIL; Password = $secrets.DEMO_ADMIN_PASSWORD }
$a = Invoke-Api 'POST' '/api/auth/login' 'a' $loginBody ''
$b = Invoke-Api 'POST' '/api/auth/login' 'b' $loginBody ''
if ($a.Status -ne 200 -or $b.Status -ne 200) { throw "Login failed: A=$($a.Status), B=$($b.Status)" }
$tokenA = $a.Data.access_token
$tokenB = $b.Data.access_token

$unauthorized = Invoke-Api 'GET' '/api/students/' 'a' $null ''
$wrongTenant = Invoke-Api 'GET' '/api/students/' 'b' $null $tokenA
$invalidToken = Invoke-Api 'GET' '/api/students/' 'a' $null 'invalid.token.value'
if ($unauthorized.Status -ne 401 -or $wrongTenant.Status -ne 403 -or $invalidToken.Status -ne 401) {
    throw "Auth isolation failed: $($unauthorized.Status)/$($wrongTenant.Status)/$($invalidToken.Status)"
}

$id = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$studentA = Invoke-Api 'POST' '/api/students/' 'a' @{ StudentNumber = "A-$id"; FullName = 'Tenant A Student'; TenantId = '22222222-2222-4222-8222-222222222222' } $tokenA
$studentB = Invoke-Api 'POST' '/api/students/' 'b' @{ StudentNumber = "B-$id"; FullName = 'Tenant B Student' } $tokenB
if ($studentA.Status -ne 201 -or $studentB.Status -ne 201) { throw 'Create students failed' }
if ($studentA.Data.tenantId -ne '11111111-1111-4111-8111-111111111111') { throw 'Client tenant ID was trusted' }
$crossRead = Invoke-Api 'GET' "/api/students/$($studentB.Data.id)" 'a' $null $tokenA
$crossUpdate = Invoke-Api 'PUT' "/api/students/$($studentB.Data.id)" 'a' @{ StudentNumber = "B-$id"; FullName = 'Tampered' } $tokenA
$crossDelete = Invoke-Api 'DELETE' "/api/students/$($studentB.Data.id)" 'a' $null $tokenA
$bAfter = Invoke-Api 'GET' "/api/students/$($studentB.Data.id)" 'b' $null $tokenB
if ($crossRead.Status -ne 404 -or $crossUpdate.Status -ne 404 -or $crossDelete.Status -ne 404 -or
    $bAfter.Status -ne 200 -or $bAfter.Data.fullName -ne 'Tenant B Student') {
    throw "Cross-tenant operations failed: $($crossRead.Status)/$($crossUpdate.Status)/$($crossDelete.Status)/$($bAfter.Status)"
}

$courseA = Invoke-Api 'POST' '/api/courses/' 'a' @{ Code = "C-$id"; Title = 'Tenant A Course' } $tokenA
$courseB = Invoke-Api 'POST' '/api/courses/' 'b' @{ Code = "D-$id"; Title = 'Tenant B Course' } $tokenB
$coursesB = Invoke-Api 'GET' '/api/courses/' 'b' $null $tokenB
if ($courseA.Status -ne 201 -or $courseB.Status -ne 201 -or $coursesB.Status -ne 200 -or
    @($coursesB.Data | Where-Object { $_.id -eq $courseA.Data.id }).Count -ne 0) { throw 'Course isolation failed' }
$courseCrossRead = Invoke-Api 'GET' "/api/courses/$($courseB.Data.id)" 'a' $null $tokenA
$courseCrossUpdate = Invoke-Api 'PUT' "/api/courses/$($courseB.Data.id)" 'a' @{ Code = "D-$id"; Title = 'Tampered' } $tokenA
$courseCrossDelete = Invoke-Api 'DELETE' "/api/courses/$($courseB.Data.id)" 'a' $null $tokenA
$courseBStillExists = Invoke-Api 'GET' "/api/courses/$($courseB.Data.id)" 'b' $null $tokenB
if ($courseCrossRead.Status -ne 404 -or $courseCrossUpdate.Status -ne 404 -or $courseCrossDelete.Status -ne 404 -or
    $courseBStillExists.Status -ne 200 -or $courseBStillExists.Data.title -ne 'Tenant B Course') { throw 'Course CRUD isolation failed' }
$courseUpdated = Invoke-Api 'PUT' "/api/courses/$($courseA.Data.id)" 'a' @{ Code = "C-$id"; Title = 'Updated Course' } $tokenA
$courseDeleted = Invoke-Api 'DELETE' "/api/courses/$($courseA.Data.id)" 'a' $null $tokenA
if ($courseUpdated.Status -ne 204 -or $courseDeleted.Status -ne 204) { throw 'Course CRUD failed' }

$catalogCases = @(
    @{ Path = 'lecturers'; A = @{ EmployeeNumber = "L-A-$id"; FullName = 'Lecturer A'; Email = "a-$id@example.test" }; B = @{ EmployeeNumber = "L-B-$id"; FullName = 'Lecturer B'; Email = "b-$id@example.test" }; Changed = @{ EmployeeNumber = "L-A-$id"; FullName = 'Updated Lecturer'; Email = "a-$id@example.test" } },
    @{ Path = 'semesters'; A = @{ Code = "S-A-$id"; Name = 'Semester A'; StartsOn = '2027-01-01'; EndsOn = '2027-05-31' }; B = @{ Code = "S-B-$id"; Name = 'Semester B'; StartsOn = '2027-01-01'; EndsOn = '2027-05-31' }; Changed = @{ Code = "S-A-$id"; Name = 'Updated Semester'; StartsOn = '2027-01-01'; EndsOn = '2027-06-01' } }
)
foreach ($case in $catalogCases) {
    $path = $case.Path
    $itemA = Invoke-Api 'POST' "/api/$path/" 'a' $case.A $tokenA
    $itemB = Invoke-Api 'POST' "/api/$path/" 'b' $case.B $tokenB
    if ($itemA.Status -ne 201 -or $itemB.Status -ne 201) { throw "$path create failed" }
    $crossRead = Invoke-Api 'GET' "/api/$path/$($itemB.Data.id)" 'a' $null $tokenA
    $crossUpdate = Invoke-Api 'PUT' "/api/$path/$($itemB.Data.id)" 'a' $case.Changed $tokenA
    $crossDelete = Invoke-Api 'DELETE' "/api/$path/$($itemB.Data.id)" 'a' $null $tokenA
    $ownUpdate = Invoke-Api 'PUT' "/api/$path/$($itemA.Data.id)" 'a' $case.Changed $tokenA
    $ownDelete = Invoke-Api 'DELETE' "/api/$path/$($itemA.Data.id)" 'a' $null $tokenA
    $bRemains = Invoke-Api 'GET' "/api/$path/$($itemB.Data.id)" 'b' $null $tokenB
    if ($crossRead.Status -ne 404 -or $crossUpdate.Status -ne 404 -or $crossDelete.Status -ne 404 -or
        $ownUpdate.Status -ne 204 -or $ownDelete.Status -ne 204 -or $bRemains.Status -ne 200) {
        throw "$path CRUD isolation failed"
    }
}

Write-Output 'PASS: JWT login A/B, 401 invalid/absent token, 403 tenant mismatch, student/course/lecturer/semester CRUD isolation, tenant spoof ignored.'
