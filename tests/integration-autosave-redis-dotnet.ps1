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
# C4 write-behind autosave: Redis key scoped by the server-side tenant, batch flush to PostgreSQL, submit stays durable.
function Redis([string[]]$Arguments) {
    $output = docker compose --env-file (Join-Path $PSScriptRoot '..\.env.dotnet') -f (Join-Path $PSScriptRoot '..\compose.dotnet.yaml') exec -T net-redis redis-cli @Arguments
    if ($LASTEXITCODE -ne 0) { throw 'redis-cli failed' }
    return $output
}
function PgScalar([string]$Sql) {
    $output = $Sql | docker compose --env-file (Join-Path $PSScriptRoot '..\.env.dotnet') -f (Join-Path $PSScriptRoot '..\compose.dotnet.yaml') exec -T net-db psql -U postgres -d educore_net -tA
    if ($LASTEXITCODE -ne 0) { throw 'psql failed' }
    return ($output | Select-Object -First 1)
}
$tenantA = '11111111-1111-4111-8111-111111111111'; $tenantB = '22222222-2222-4222-8222-222222222222'
$adminBody = @{ Email = $secrets.DEMO_ADMIN_EMAIL; Password = $secrets.DEMO_ADMIN_PASSWORD }
function Setup([string]$Tenant) {
    $admin = (CallApi 'POST' '/api/auth/login' $Tenant $adminBody '').Data.access_token
    $unique = [Guid]::NewGuid().ToString('N').Substring(0, 10)
    $password = "Redis-$([Guid]::NewGuid().ToString('N'))"
    $student = CallApi 'POST' '/api/students/' $Tenant @{ StudentNumber = "RD-$unique"; FullName = 'Redis autosave' } $admin
    $null = CallApi 'POST' '/api/student-accounts/' $Tenant @{ StudentId = $student.Data.id; Email = "rd-$unique@example.test"; Password = $password } $admin
    $now = [DateTimeOffset]::UtcNow
    $exam = CallApi 'POST' '/api/exams/' $Tenant @{ Title = "Redis $unique"; OpensAt = $now.AddMinutes(-1).ToString('o'); ClosesAt = $now.AddMinutes(30).ToString('o') } $admin
    $question = CallApi 'POST' "/api/exams/$($exam.Data.id)/questions" $Tenant @{ Prompt = 'Autosave?' } $admin
    $attempt = CallApi 'POST' "/api/exams/$($exam.Data.id)/attempts" $Tenant @{ StudentId = $student.Data.id } $admin
    $login = CallApi 'POST' '/api/auth/login' $Tenant @{ Email = "rd-$unique@example.test"; Password = $password } ''
    if ($attempt.Status -ne 200 -or $login.Status -ne 200) { throw "Setup failed for $Tenant" }
    return @{ Token = $login.Data.access_token; Attempt = $attempt.Data.id; Student = $student.Data.id; Question = $question.Data.id }
}
$a = Setup 'a'; $b = Setup 'b'
$save = CallApi 'PUT' "/api/exam-attempts/$($a.Attempt)/answers" 'a' @{ Sequence = 3; Answers = @{ "$($a.Question)" = 'draft-A-3' } } $a.Token
if ($save.Status -ne 200 -or -not $save.Data.buffered -or $save.Data.sequence -ne 3) { throw "Write-behind autosave not used: $($save.Status)" }
$older = CallApi 'PUT' "/api/exam-attempts/$($a.Attempt)/answers" 'a' @{ Sequence = 2; Answers = @{ "$($a.Question)" = 'stale' } } $a.Token
if ($older.Data.applied -ne $false -or $older.Data.sequence -ne 3) { throw 'Older revision overwrote a newer draft' }
$keyA = "tenant:$tenantA`:student:$($a.Student):attempt:$($a.Attempt)"
if ((Redis @('HGET', $keyA, 'revision')) -ne '3') { throw 'Draft not stored under the tenant A key' }
if (@(Redis @('--scan', '--pattern', "tenant:$tenantB`:*attempt:$($a.Attempt)*")).Where({ $_ }).Count -ne 0) { throw 'Tenant A draft appeared under a tenant B key' }
# Tenant A token cannot reach the tenant B route, and a tenant B student cannot read tenant A's attempt or draft.
if ((CallApi 'GET' "/api/exam-attempts/$($a.Attempt)" 'b' $null $a.Token).Status -ne 403) { throw 'Token A + header B was not rejected' }
if ((CallApi 'GET' "/api/exam-attempts/$($a.Attempt)" 'b' $null $b.Token).Status -ne 404) { throw 'Tenant B read tenant A attempt' }
if ((CallApi 'PUT' "/api/exam-attempts/$($a.Attempt)/answers" 'b' @{ Sequence = 9; Answers = @{ "$($a.Question)" = 'evil' } } $b.Token).Status -ne 404) { throw 'Tenant B wrote tenant A draft' }
if ((Redis @('HGET', $keyA, 'answers')) -notmatch 'draft-A-3') { throw 'Tenant A draft was modified' }
$view = CallApi 'GET' "/api/exam-attempts/$($a.Attempt)" 'a' $null $a.Token
if ($view.Data.attempt.answerRevision -ne 3) { throw 'Buffered draft not merged into attempt view' }
# Batch flush to PostgreSQL by the worker.
$flushed = $false
for ($i = 0; $i -lt 30 -and -not $flushed; $i++) {
    Start-Sleep -Milliseconds 500
    $flushed = (PgScalar "SELECT ""AnswerRevision"" FROM exam_attempts WHERE ""TenantId""='$tenantA' AND ""Id""='$($a.Attempt)'") -eq '3'
}
if (-not $flushed) { throw 'Draft was not flushed to PostgreSQL' }
# Submit is still a durable PostgreSQL commit before 202.
$key = [Guid]::NewGuid().ToString()
$submit = CallApi 'POST' "/api/exam-attempts/$($a.Attempt)/submit" 'a' @{ IdempotencyKey = $key; Answers = @{ "$($a.Question)" = 'final' } } $a.Token
$persisted = PgScalar "SELECT count(*) FROM exam_submissions WHERE ""TenantId""='$tenantA' AND ""IdempotencyKey""='$key'"
if ($submit.Status -ne 202 -or $persisted -ne '1') { throw "Submit not durable: $($submit.Status)/$persisted" }
$after = CallApi 'PUT' "/api/exam-attempts/$($a.Attempt)/answers" 'a' @{ Sequence = 10; Answers = @{ "$($a.Question)" = 'late' } } $a.Token
if ($after.Status -ne 409) { throw "Autosave after submit was accepted: $($after.Status)" }
Write-Output "PASS: write-behind autosave buffered in Redis (rev CAS), key tenant-scoped, A/B isolation (403/404), batch flush to PostgreSQL, submit durable, autosave after submit 409"
