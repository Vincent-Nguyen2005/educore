param([string]$BaseUrl = 'http://127.0.0.1:8082')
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
$login = @{ Email = $secrets.DEMO_ADMIN_EMAIL; Password = $secrets.DEMO_ADMIN_PASSWORD }
$a = Api 'POST' '/api/auth/login' 'a' $login ''
$b = Api 'POST' '/api/auth/login' 'b' $login ''
if ($a.Status -ne 200 -or $b.Status -ne 200) { throw 'Admin login failed' }
$aToken = $a.Data.access_token; $bToken = $b.Data.access_token
$invalid = Api 'POST' '/api/grading/formulas' 'a' @{ AttendanceWeight = 20; MidtermWeight = 30; FinalWeight = 49 } $aToken
if ($invalid.Status -ne 400) { throw 'Invalid weights accepted' }
$formulaA = Api 'POST' '/api/grading/formulas' 'a' @{ AttendanceWeight = 20; MidtermWeight = 30; FinalWeight = 50 } $aToken
$formulaB = Api 'POST' '/api/grading/formulas' 'b' @{ AttendanceWeight = 10; MidtermWeight = 30; FinalWeight = 60 } $bToken
if ($formulaA.Status -ne 201 -or $formulaB.Status -ne 201) { throw 'Formula draft creation failed' }
$publishA = Api 'POST' "/api/grading/formulas/$($formulaA.Data.version)/publish" 'a' $null $aToken
$publishB = Api 'POST' "/api/grading/formulas/$($formulaB.Data.version)/publish" 'b' $null $bToken
if ($publishA.Status -ne 200 -or $publishB.Status -ne 200) { throw 'Formula publish failed' }
$scores = @{ Attendance = 8; Midterm = 7; Final = 9 }
$previewA = Api 'POST' '/api/grading/preview' 'a' $scores $aToken
$previewB = Api 'POST' '/api/grading/preview' 'b' $scores $bToken
if ($previewA.Status -ne 200 -or $previewB.Status -ne 200 -or $previewA.Data.total -ne 8.2 -or $previewB.Data.total -ne 8.3) {
    throw "Tenant formula mismatch: A=$($previewA.Data.total), B=$($previewB.Data.total)"
}
$student = Api 'POST' '/api/students/' 'a' @{ StudentNumber = "GRADE-$([Guid]::NewGuid().ToString('N').Substring(0, 12))"; FullName = 'Grading Test Student' } $aToken
if ($student.Status -ne 201) { throw 'Student creation failed' }
$result = Api 'POST' '/api/grading/results' 'a' @{ StudentId = $student.Data.id; Attendance = 8; Midterm = 7; Final = 9 } $aToken
if ($result.Status -ne 201 -or $result.Data.total -ne 8.2) { throw 'Grade snapshot creation failed' }
$formulaA2 = Api 'POST' '/api/grading/formulas' 'a' @{ AttendanceWeight = 0; MidtermWeight = 0; FinalWeight = 100 } $aToken
$publishA2 = Api 'POST' "/api/grading/formulas/$($formulaA2.Data.version)/publish" 'a' $null $aToken
$newPreview = Api 'POST' '/api/grading/preview' 'a' $scores $aToken
$oldSnapshot = Api 'GET' "/api/grading/results/$($result.Data.id)" 'a' $null $aToken
$crossTenant = Api 'GET' "/api/grading/results/$($result.Data.id)" 'b' $null $bToken
$rollback = Api 'POST' "/api/grading/formulas/$($formulaA.Data.version)/publish" 'a' $null $aToken
$afterRollback = Api 'POST' '/api/grading/preview' 'a' $scores $aToken
$bUnaffected = Api 'POST' '/api/grading/preview' 'b' $scores $bToken
if ($formulaA2.Status -ne 201 -or $publishA2.Status -ne 200 -or $newPreview.Data.total -ne 9 -or
    $oldSnapshot.Data.total -ne 8.2 -or $oldSnapshot.Data.formulaVersion -ne $formulaA.Data.version -or
    $crossTenant.Status -ne 404 -or $rollback.Status -ne 200 -or $afterRollback.Data.total -ne 8.2 -or $bUnaffected.Data.total -ne 8.3) {
    throw 'Formula versioning, rollback, snapshot or tenant isolation failed'
}
Write-Output 'PASS: A=8.2, B=8.3; invalid weights rejected; formula publish/rollback, immutable grade snapshot, cross-tenant access denied.'
