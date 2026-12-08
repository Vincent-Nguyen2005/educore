param([int]$Count = 100, [int]$Seconds = 10, [ValidatePattern('^[a-z][a-z0-9-]{0,30}$')][string]$Tenant = 'loadtest', [switch]$NoBuild,
    [string]$BaseUrl = 'http://127.0.0.1:8082', [switch]$NoMetrics, [long]$CpuAffinityMask = 0)
# -BaseUrl accepts a comma-separated list (e.g. 'http://127.0.0.1:8082,http://127.0.0.1:8084'): requests are spread round-robin
# over the API instances, like an external load balancer.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$envPath = Join-Path $root '.env.dotnet'
$values = @{}
Get-Content -LiteralPath $envPath | ForEach-Object {
    $parts = $_ -split '=', 2
    if ($parts.Count -eq 2) { $values[$parts[0]] = $parts[1] }
}
$env:EDUCORE_LOAD_DB_PASSWORD = $values.POSTGRES_ADMIN_PASSWORD
# Run progress/verdict is written to public.load_test_runs as the unprivileged app role (FORCE RLS).
$env:EDUCORE_LOAD_APP_DB_PASSWORD = $values.APP_DB_PASSWORD
$env:EDUCORE_LOAD_JWT_KEY = $values.JWT_KEY
$env:EDUCORE_LOAD_BASE_URL = ($BaseUrl -split ',')[0]
$env:EDUCORE_LOAD_BASE_URLS = $BaseUrl
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$resultsDir = Join-Path $root 'results'
$statsPath = Join-Path $resultsDir "metrics-$Count-$Seconds-$Tenant-$stamp.stats.jsonl"
$logPath = Join-Path $resultsDir "metrics-$Count-$Seconds-$Tenant-$stamp.app.jsonl"
$since = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
$statsJob = $null
if (-not $NoMetrics) {
    # Container CPU/memory sampled about once per second while the run is active.
    $statsJob = Start-Job -ArgumentList $statsPath -ScriptBlock {
        param($path)
        while ($true) {
            $at = (Get-Date).ToUniversalTime().ToString('o')
            docker stats --no-stream --format '{{json .}}' | ForEach-Object { "{""at"":""$at"",""s"":$_}" } | Add-Content -LiteralPath $path
        }
    }
}
try {
    if ($CpuAffinityMask -gt 0) {
        # Limit the load generator (child processes inherit affinity on Windows) so it competes less with the stack.
        $self = [System.Diagnostics.Process]::GetCurrentProcess()
        $self.ProcessorAffinity = [IntPtr]$CpuAffinityMask
        $self.PriorityClass = 'BelowNormal'
    }
    $runArgs = @('run', '-c', 'Release')
    if ($NoBuild) { $runArgs += '--no-build' }
    $runArgs += @('--project', (Join-Path $PSScriptRoot 'EduCore.LoadTests\EduCore.LoadTests.csproj'), '--', $Count, $Seconds, $Tenant)
    $runStarted = Get-Date
    dotnet @runArgs
    if ($LASTEXITCODE -ne 0) { throw "Load test failed with exit code $LASTEXITCODE" }
    $resultFile = Get-ChildItem (Join-Path $root 'results') -Filter "qa01-dotnet-$Count-$Seconds-*.json" | Where-Object { $_.LastWriteTime -ge $runStarted } |
        Sort-Object LastWriteTime | Select-Object -Last 1
    if ($resultFile) {
        $r = Get-Content -LiteralPath $resultFile.FullName -Raw | ConvertFrom-Json
        # ADR-009 primary criterion, then the secondary "ACK inside the window" metric.
        $primary = $r.requestsStartedWithinSchedule -eq $Count -and $r.acknowledged -eq $Count -and $null -ne $r.p95Ms -and $r.p95Ms -lt 1000 -and $r.lostAcknowledged -eq 0 -and $r.duplicates -eq 0
        "CRITERION_PRIMARY  (ADR-009) started<=${Seconds}s $($r.requestsStartedWithinSchedule)/$Count, acknowledged $($r.acknowledged)/$Count, p95 $($r.p95Ms) ms, lost $($r.lostAcknowledged), dup $($r.duplicates) -> $(if ($primary) { 'PASS' } else { 'FAIL' })"
        "API_INSTANCES $($r.apiInstances) (requests per instance: $($r.requestsPerApiInstance -join ', '); base URLs: $($r.baseUrls))"
        "CRITERION_SECONDARY ack<=${Seconds}s $($r.acknowledgedWithinSchedule)/$Count ($([math]::Round(100.0 * $r.acknowledgedWithinSchedule / $Count, 2)) %) -> $(if ($r.acknowledgedWithinSchedule -eq $Count) { 'all inside window' } else { 'not all inside window' })"
    }
} finally {
    Remove-Item Env:\EDUCORE_LOAD_DB_PASSWORD, Env:\EDUCORE_LOAD_APP_DB_PASSWORD, Env:\EDUCORE_LOAD_JWT_KEY, Env:\EDUCORE_LOAD_BASE_URL, Env:\EDUCORE_LOAD_BASE_URLS -ErrorAction SilentlyContinue
    if ($statsJob) { Stop-Job $statsJob; Remove-Job $statsJob -Force }
}
if (-not $NoMetrics) {
    Push-Location $root
    try {
        $services = @('net-api', 'net-publisher') + @(docker compose --env-file .env.dotnet -f compose.dotnet.yaml ps --services 2>$null | Where-Object { $_ -eq 'net-api2' })
        $lines = docker compose --env-file .env.dotnet -f compose.dotnet.yaml logs --no-log-prefix --since $since @services 2>$null |
            Select-String -Pattern '(SUBMIT|OUTBOX|GROUPCOMMIT)_METRICS (\{.*\})' | ForEach-Object {
                $m = $_.Matches[0]; "{""kind"":""$($m.Groups[1].Value)"",""m"":$($m.Groups[2].Value)}" }
        $lines | Set-Content -LiteralPath $logPath -Encoding utf8
    } finally { Pop-Location }
    $app = @($lines | ForEach-Object { $_ | ConvertFrom-Json })
    $submit = @($app | Where-Object kind -eq 'SUBMIT' | ForEach-Object m)
    $outbox = @($app | Where-Object kind -eq 'OUTBOX' | ForEach-Object m)
    function MaxOf($items, [scriptblock]$selector) { $v = @($items | ForEach-Object $selector | Where-Object { $null -ne $_ }); if ($v.Count) { ($v | Measure-Object -Maximum).Maximum } else { $null } }
    $stats = @(if (Test-Path $statsPath) { Get-Content $statsPath | ForEach-Object { $_ | ConvertFrom-Json } })
    $cpu = $stats | Group-Object { $_.s.Name } | ForEach-Object {
        [pscustomobject]@{ container = $_.Name; maxCpuPct = (($_.Group | ForEach-Object { [double]($_.s.CPUPerc -replace '%','') }) | Measure-Object -Maximum).Maximum } } |
        Where-Object { $_.container -like 'educore-*' } | Sort-Object maxCpuPct -Descending
    # Mean DB CPU over the samples where the submit path was active (net-db CPU above 5 %), for before/after comparisons.
    $dbSamples = @($stats | Where-Object { $_.s.Name -eq 'educore-net-db-1' } | ForEach-Object { [double]($_.s.CPUPerc -replace '%','') } | Where-Object { $_ -gt 5 })
    $group = @($app | Where-Object kind -eq 'GROUPCOMMIT' | ForEach-Object m)
    $summary = [ordered]@{
        secondsWithSubmitActivity = $submit.Count
        peakInFlight = MaxOf $submit { $_.maxInFlight }
        maxAdmissionWaitP95Ms = MaxOf $submit { $_.admissionWaitMs.p95 }
        maxDbOpenP95Ms = MaxOf $submit { $_.dbOpenMs.p95 }
        maxTxP95Ms = MaxOf $submit { $_.txMs.p95 }
        maxServerP95Ms = MaxOf $submit { $_.serverMs.p95 }
        maxThreadPoolPending = MaxOf $submit { $_.threadPool.pending }
        maxThreadPoolThreads = MaxOf $submit { $_.threadPool.threads }
        serverStatusCodes = ($submit | ForEach-Object { $_.codes.PSObject.Properties } | Group-Object Name | ForEach-Object { "$($_.Name)=$(($_.Group | Measure-Object Value -Sum).Sum)" }) -join ' '
        maxOutboxPending = MaxOf $outbox { $_.pending }
        maxQueueDepth = MaxOf $outbox { $_.queueDepth }
        dbCpuMeanActivePct = if ($dbSamples.Count) { [math]::Round(($dbSamples | Measure-Object -Average).Average, 1) } else { $null }
        dbCpuActiveSamples = $dbSamples.Count
        groupCommitBatches = ($group | Measure-Object batches -Sum).Sum
        groupCommitAvgBatch = if ($group.Count) { [math]::Round((($group | Measure-Object items -Sum).Sum) / [math]::Max(1, ($group | Measure-Object batches -Sum).Sum), 2) } else { $null }
        containerMaxCpuPct = ($cpu | ForEach-Object { "$($_.container -replace '^educore-','')=$([math]::Round($_.maxCpuPct))%" }) -join ' '
        appMetricsFile = (Resolve-Path $logPath).Path.Substring($root.Path.Length + 1)
        dockerStatsFile = if (Test-Path $statsPath) { (Resolve-Path $statsPath).Path.Substring($root.Path.Length + 1) } else { $null }
    }
    "METRICS_SUMMARY $($summary | ConvertTo-Json -Compress)"
}
