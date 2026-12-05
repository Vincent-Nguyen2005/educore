param([string]$BaseUrl = 'http://127.0.0.1:8082', [switch]$BrokerOutage, [switch]$WorkerOutage, [switch]$RestartApi)
$ErrorActionPreference = 'Stop'
$secrets = @{}
Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\.env.dotnet') | ForEach-Object {
    $parts = $_ -split '=', 2
    if ($parts.Count -eq 2) { $secrets[$parts[0]] = $parts[1] }
}
function CallApi {
    param([string]$Method, [string]$Path, [string]$Tenant, [object]$Body, [string]$Token)
    $headers = @{ 'X-Tenant-Slug' = $Tenant }
    if ($Token) { $headers.Authorization = "Bearer $Token" }
    $args = @{ Uri = "$BaseUrl$Path"; Method = $Method; Headers = $headers; UseBasicParsing = $true }
    if ($null -ne $Body) { $args.Body = ConvertTo-Json -InputObject $Body -Compress -Depth 8; $args.ContentType = 'application/json' }
    try {
        $response = Invoke-WebRequest @args
        return @{ Status = [int]$response.StatusCode; Data = ($response.Content | ConvertFrom-Json) }
    } catch [System.Net.WebException] {
        if ($null -eq $_.Exception.Response) { throw }
        return @{ Status = [int]$_.Exception.Response.StatusCode; Data = $null }
    }
}
$adminBody = @{ Email = $secrets.DEMO_ADMIN_EMAIL; Password = $secrets.DEMO_ADMIN_PASSWORD }
$adminA = CallApi 'POST' '/api/auth/login' 'a' $adminBody ''
$adminB = CallApi 'POST' '/api/auth/login' 'b' $adminBody ''
if ($adminA.Status -ne 200 -or $adminB.Status -ne 200) { throw 'Admin login failed' }
$unique = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$student = CallApi 'POST' '/api/students/' 'a' @{ StudentNumber = "EX-$unique"; FullName = 'Exam Test Student' } $adminA.Data.access_token
if ($student.Status -ne 201) { throw "Student creation: $($student.Status)" }
$studentPassword = [Guid]::NewGuid().ToString('N')
$account = CallApi 'POST' '/api/student-accounts/' 'a' @{ StudentId = $student.Data.id; Email = "exam-$unique@example.test"; Password = $studentPassword } $adminA.Data.access_token
if ($account.Status -ne 201) { throw "Student account: $($account.Status)" }
$now = [DateTimeOffset]::UtcNow
$exam = CallApi 'POST' '/api/exams/' 'a' @{ Title = "Exam $unique"; OpensAt = $now.AddMinutes(-1).ToString('o'); ClosesAt = $now.AddMinutes(30).ToString('o') } $adminA.Data.access_token
if ($exam.Status -ne 201) { throw "Exam creation: $($exam.Status)" }
$question = CallApi 'POST' "/api/exams/$($exam.Data.id)/questions" 'a' @{ Prompt = 'What is 2 + 2?' } $adminA.Data.access_token
if ($question.Status -ne 201) { throw "Question creation: $($question.Status)" }
$attempt = CallApi 'POST' "/api/exams/$($exam.Data.id)/attempts" 'a' @{ StudentId = $student.Data.id } $adminA.Data.access_token
if ($attempt.Status -ne 200) { throw "Attempt creation: $($attempt.Status)" }
$login = CallApi 'POST' '/api/auth/login' 'a' @{ Email = "exam-$unique@example.test"; Password = $studentPassword } ''
if ($login.Status -ne 200 -or $login.Data.role -ne 'Student' -or
    $login.Data.tenantId -ne $student.Data.tenantId -or $login.Data.studentId -ne $student.Data.id) { throw 'Student login identity failed' }
$token = $login.Data.access_token
$view = CallApi 'GET' "/api/exam-attempts/$($attempt.Data.id)" 'a' $null $token
if ($view.Status -ne 200 -or @($view.Data.questions).Count -ne 1) { throw 'Student cannot read own exam' }
$wrongTenant = CallApi 'GET' "/api/exam-attempts/$($attempt.Data.id)" 'b' $null $token
if ($wrongTenant.Status -ne 403) { throw 'JWT tenant mismatch was not rejected' }
$answerMap = @{ "$($question.Data.id)" = '4' }
$autosave = CallApi 'PUT' "/api/exam-attempts/$($attempt.Data.id)/answers" 'a' @{ Sequence = 1; Answers = $answerMap } $token
$stale = CallApi 'PUT' "/api/exam-attempts/$($attempt.Data.id)/answers" 'a' @{ Sequence = 1; Answers = @{ "$($question.Data.id)" = 'wrong' } } $token
if ($autosave.Status -ne 200 -or $autosave.Data.applied -ne $true -or
    $stale.Status -ne 200 -or $stale.Data.sequence -ne 1 -or $stale.Data.applied -ne $false) { throw 'Autosave sequence check failed' }
if ($RestartApi) {
    $restartWatch = [Diagnostics.Stopwatch]::StartNew()
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml restart net-api | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'API restart failed' }
    $recovered = $false
    for ($i = 0; $i -lt 60; $i++) {
        try {
            $restored = CallApi 'GET' "/api/exam-attempts/$($attempt.Data.id)" 'a' $null $token
            if ($restored.Status -eq 200) { $recovered = $true; break }
        } catch { }
        Start-Sleep -Seconds 1
    }
    if (-not $recovered) { throw 'API did not recover within 60 seconds' }
    $script:rtoSeconds = [Math]::Round($restartWatch.Elapsed.TotalSeconds, 2)
}
$restoredView = CallApi 'GET' "/api/exam-attempts/$($attempt.Data.id)" 'a' $null $token
if ($restoredView.Status -ne 200 -or $restoredView.Data.attempt.answerRevision -ne 1 -or
    $restoredView.Data.attempt.answersJson -notlike '*4*') { throw 'Autosave not restored from PostgreSQL' }
$key = [Guid]::NewGuid().ToString()
$body = @{ IdempotencyKey = $key; Answers = $answerMap }
if ($BrokerOutage) {
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml stop net-rabbit | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot stop RabbitMQ for outage test' }
}
if ($WorkerOutage) {
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml stop net-worker | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot stop worker for outage test' }
}
try {
    $first = CallApi 'POST' "/api/exam-attempts/$($attempt.Data.id)/submit" 'a' $body $token
    $second = CallApi 'POST' "/api/exam-attempts/$($attempt.Data.id)/submit" 'a' $body $token
} finally {
    if ($BrokerOutage) {
        docker compose --env-file .env.dotnet -f compose.dotnet.yaml up -d net-rabbit | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Cannot restart RabbitMQ after outage test' }
    }
    if ($WorkerOutage) {
        docker compose --env-file .env.dotnet -f compose.dotnet.yaml up -d net-worker | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Cannot restart worker after outage test' }
    }
}
if ($first.Status -ne 202 -or $second.Status -ne 202 -or $first.Data.id -ne $second.Data.id) { throw "Idempotent receipt failed: $($first.Status)/$($second.Status)" }
$conflict = CallApi 'POST' "/api/exam-attempts/$($attempt.Data.id)/submit" 'a' @{ IdempotencyKey = ([Guid]::NewGuid().ToString()); Answers = $body.Answers } $token
if ($conflict.Status -ne 409) { throw 'Different idempotency key was not rejected' }
# C5 ambiguous ACK: the receipt is found again by the Idempotency-Key; other tenants/admins cannot use the lookup.
$byKey = CallApi 'GET' "/api/receipts/by-key/$($body.IdempotencyKey)" 'a' $null $token
if ($byKey.Status -ne 200 -or $byKey.Data.id -ne $first.Data.id) { throw "Receipt lookup by key failed: $($byKey.Status)" }
if ((CallApi 'GET' "/api/receipts/by-key/$([Guid]::NewGuid())" 'a' $null $token).Status -ne 404) { throw 'Unknown key did not return 404' }
if ((CallApi 'GET' "/api/receipts/by-key/$($body.IdempotencyKey)" 'b' $null $token).Status -ne 403) { throw 'Cross-tenant key lookup was not rejected' }
$status = $null
for ($i = 0; $i -lt 120; $i++) {
    $status = CallApi 'GET' "/api/exam-attempts/receipts/$($first.Data.id)" 'a' $null $token
    if ($status.Status -eq 200 -and $status.Data.status -eq 'Processed') { break }
    Start-Sleep -Milliseconds 500
}
if ($status.Status -ne 200 -or $status.Data.status -ne 'Processed') { throw "Worker did not process receipt: $($status.Status)/$($status.Data.status)" }
Write-Output "PASS: exam/question/attempt/student auth, tenant mismatch, durable receipt, idempotent retry, receipt lookup by key, worker processed receipt $($first.Data.id)"
if ($RestartApi) { Write-Output "API restart RTO: $rtoSeconds seconds; autosaved answer and revision recovered" }
