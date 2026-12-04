param([Parameter(Mandatory)][ValidateSet('BeforeCommit','AfterCommitBeforeAck')][string]$Stage)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Push-Location $root
try {
    $fixture = (& (Join-Path $PSScriptRoot 'setup-browser-exam.ps1')) | ConvertFrom-Json
    $headers = @{ 'X-Tenant-Slug' = $fixture.tenant }
    $login = Invoke-RestMethod -Uri 'http://127.0.0.1:8082/api/auth/login' -Method Post -Headers $headers -ContentType 'application/json' -Body (@{ email=$fixture.email; password=$fixture.password } | ConvertTo-Json)
    $headers.Authorization = "Bearer $($login.access_token)"
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml stop net-worker | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not stop normal worker' }
    try {
        $answers = @{ "$($fixture.questionId)" = '4' }
        $body = @{ idempotencyKey = [Guid]::NewGuid().ToString(); answers = $answers } | ConvertTo-Json -Depth 4
        $receipt = Invoke-RestMethod -Uri "http://127.0.0.1:8082/api/exam-attempts/$($fixture.attemptId)/submit" -Method Post -Headers $headers -ContentType 'application/json' -Body $body
        $ErrorActionPreference = 'Continue'
        try { $trace = @(docker compose --env-file .env.dotnet -f compose.dotnet.yaml run --rm --no-deps -e ASPNETCORE_ENVIRONMENT=FaultTest -e FaultInjection__Enabled=true -e FaultInjection__ReceiptId=$($receipt.id) -e FaultInjection__Stage=$Stage net-worker 2>&1) }
        finally { $ErrorActionPreference = 'Stop' }
        if ($LASTEXITCODE -eq 0 -or (($trace | Out-String) -notmatch "FAULT_INJECTION checkpoint=$Stage receipt=$($receipt.id)")) {
            throw 'Fault worker did not crash at the selected checkpoint'
        }
        $query = 'SELECT r."Status",s."Status",(SELECT count(*) FROM public.exam_submissions WHERE "AttemptId"=''{0}''),(SELECT count(*) FROM public.submission_receipts WHERE "SubmissionId"=s."Id") FROM public.submission_receipts r JOIN public.exam_submissions s ON (r."TenantId",r."SubmissionId")=(s."TenantId",s."Id") WHERE r."Id"=''{1}'';' -f $fixture.attemptId,$receipt.id
        $afterCrash = ($query | docker exec -i neducore-net-db-1 psql -U postgres -d educore_net -tA | Select-Object -Last 1)
        if ($LASTEXITCODE -ne 0) { throw 'Cannot query receipt after fault' }
        $fields = $afterCrash -split '\|'
        $expectedReceipt = if ($Stage -eq 'BeforeCommit') { 'Accepted' } else { 'Processed' }
        $expectedSubmission = if ($Stage -eq 'BeforeCommit') { 'Pending' } else { 'Processed' }
        if ($fields[0] -ne $expectedReceipt -or $fields[1] -ne $expectedSubmission -or $fields[2] -ne '1' -or $fields[3] -ne '1') {
            throw "Unexpected post-crash state: $afterCrash"
        }
    } finally {
        $recoveryWatch = [Diagnostics.Stopwatch]::StartNew()
        docker compose --env-file .env.dotnet -f compose.dotnet.yaml up --no-build -d net-worker | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not restart normal worker' }
    }
    $final = ''
    for ($i = 0; $i -lt 60; $i++) {
        $final = ($query | docker exec -i neducore-net-db-1 psql -U postgres -d educore_net -tA | Select-Object -Last 1)
        if ($final -eq 'Processed|Processed|1|1') { break }
        Start-Sleep -Seconds 1
    }
    if ($final -ne 'Processed|Processed|1|1') { throw "Worker recovery failed: $final" }
    $recoveryWatch.Stop()
    $result = @{ stage=$Stage; receiptId=$receipt.id; attemptId=$fixture.attemptId; checkpointSeen=$true; afterCrash=$afterCrash; afterRecovery=$final; recoverySeconds=[Math]::Round($recoveryWatch.Elapsed.TotalSeconds,2); duplicateSubmissions=0 }
    $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root "results/qa02-worker-$($Stage.ToLowerInvariant())-$(Get-Date -Format 'yyyyMMdd-HHmmss').json")
    $result | ConvertTo-Json
} finally { Pop-Location }
