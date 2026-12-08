param([int]$Runs = 3, [string]$Label = 'baseline', [switch]$GroupCommit, [switch]$PeakDefer, [int]$ApiReplicas = 2, [int]$Workers = 2,
    [int]$WarmupCount = 2000, [int]$WarmupSeconds = 10, [int]$CooldownSeconds = 20, [int]$GroupCommitWindowMs = 5, [int]$GroupCommitMaxBatch = 64, [switch]$NoRecreate)
# ADR-009 burst measurement (local stack, loadtest tenant only): $ApiReplicas API behind the nginx LB of compose.scale.yaml,
# $Workers grading workers, one warm-up run (not counted), then $Runs consecutive 8,000/5 s bursts. Reports median and
# min/max under the primary criterion and the secondary "ACK inside the 5 s window" metric, plus mean DB CPU while active.
# synchronous_commit, the schedule and the thresholds are not changed.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$results = Join-Path $root 'results'
$compose = @('compose', '--env-file', (Join-Path $root '.env.dotnet'), '-f', (Join-Path $root 'compose.dotnet.yaml'), '-f', (Join-Path $root 'compose.scale.yaml'))
$env:GROUP_COMMIT = if ($GroupCommit) { 'true' } else { 'false' }
$env:GROUP_COMMIT_WINDOW_MS = "$GroupCommitWindowMs"
$env:GROUP_COMMIT_MAX_BATCH = "$GroupCommitMaxBatch"
$env:PEAK_DEFER = if ($PeakDefer) { 'true' } else { 'false' }
# C6 per-replica budget: 2 x (50 + 8 batcher) + 2 x 20 worker + 20 publisher + catalog pools < max_connections 300.
$env:SUBMIT_PERMITS = '40'; $env:SUBMIT_GLOBAL_PERMITS = '40'; $env:API_DB_POOL = '50'
function Invoke-Native([scriptblock]$Block) { $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; try { & $Block 2>&1 } finally { $ErrorActionPreference = $old } }
if (-not $NoRecreate) {
    Invoke-Native { docker @compose up -d --no-build --force-recreate --scale "net-api=$ApiReplicas" --scale "net-worker=$Workers" net-api net-worker net-publisher net-lb } | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'compose up failed' }
}
$deadline = (Get-Date).AddMinutes(2)
do { Start-Sleep -Seconds 2; try { $ok = (Invoke-WebRequest -UseBasicParsing -TimeoutSec 3 'http://127.0.0.1:8082/health/live').StatusCode -eq 200 } catch { $ok = $false } } until ($ok -or (Get-Date) -gt $deadline)
if (-not $ok) { throw 'API not healthy behind the LB' }
Start-Sleep -Seconds 15  # tenant catalog refresh + exam window monitor in every replica
$config = [ordered]@{ label = $Label; apiReplicas = $ApiReplicas; workers = $Workers; groupCommit = [bool]$GroupCommit; groupCommitWindowMs = $GroupCommitWindowMs; groupCommitMaxBatch = $GroupCommitMaxBatch
    peakDefer = [bool]$PeakDefer; permitsPerReplica = 40; apiPool = 50; synchronousCommit = (Invoke-Native { docker exec educore-net-db-1 psql -U postgres -d educore_net -tAc 'show synchronous_commit' }).Trim() }
Write-Output "CONFIG $($config | ConvertTo-Json -Compress)"
$run = Join-Path $PSScriptRoot 'run-load-dotnet.ps1'
Write-Output "warm-up $WarmupCount/${WarmupSeconds}s (not counted)"
$warm = Invoke-Native { & powershell -NoProfile -ExecutionPolicy Bypass -File $run -Count $WarmupCount -Seconds $WarmupSeconds -Tenant loadtest -NoBuild -NoMetrics } | Select-String 'CRITERION_PRIMARY'
Write-Output "  $warm"
Start-Sleep -Seconds $CooldownSeconds
$rows = @()
for ($i = 1; $i -le $Runs; $i++) {
    $since = Get-Date
    $out = @(Invoke-Native { & powershell -NoProfile -ExecutionPolicy Bypass -File $run -Count 8000 -Seconds 5 -Tenant loadtest -NoBuild })
    $file = Get-ChildItem $results -Filter 'qa01-dotnet-8000-5-*.json' | Where-Object { $_.LastWriteTime -gt $since } | Sort-Object LastWriteTime | Select-Object -Last 1
    $metricsLine = $out | Where-Object { "$_" -like 'METRICS_SUMMARY *' } | Select-Object -Last 1
    $m = if ($metricsLine) { ("$metricsLine".Substring(16)) | ConvertFrom-Json } else { $null }
    if (-not $file) { Write-Output "run $i produced no result file (incomplete)"; $out | Select-Object -Last 15; $rows += [pscustomobject]@{ run = $i; incomplete = $true; pass = $false }; continue }
    $r = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
    $pass = $r.requestsStartedWithinSchedule -eq 8000 -and $r.acknowledged -eq 8000 -and $r.p95Ms -lt 1000 -and $r.lostAcknowledged -eq 0 -and $r.duplicates -eq 0
    $rows += [pscustomobject]@{ run = $i; file = $file.Name; started = $r.requestsStartedWithinSchedule; acknowledged = $r.acknowledged; ackWithin5s = $r.acknowledgedWithinSchedule
        p50Ms = $r.p50Ms; p95Ms = $r.p95Ms; p99Ms = $r.p99Ms; lastAckAt = $r.lastAcknowledgedAtSeconds; lost = $r.lostAcknowledged; duplicates = $r.duplicates; errors = $r.errors
        dispatchLagMsMax = $r.dispatchLagMsMax; drainSeconds = $r.drainSeconds; dbCpuMeanActivePct = $m.dbCpuMeanActivePct; dbCpuMaxPct = (($m.containerMaxCpuPct -split ' ' | Where-Object { $_ -like 'net-db-1=*' }) -replace 'net-db-1=|%','')
        dbCpuSecondsBurst = $r.burstCpu.'educore-net-db-1'.cpuSeconds; dbCoresBurst = $r.burstCpu.'educore-net-db-1'.meanCores; burstSeconds = $r.burstSeconds
        groupCommitAvgBatch = $m.groupCommitAvgBatch; pass = $pass }
    $out | Where-Object { "$_" -like 'CRITERION_*' } | ForEach-Object { "run ${i}: $_" }
    Write-Output ("run ${i}: db cpu during burst {0} s over {1} s = {2} cores (docker stats max {3}%), group commit avg batch {4}, drain {5}s" -f $rows[-1].dbCpuSecondsBurst, $r.burstSeconds, $rows[-1].dbCoresBurst, $rows[-1].dbCpuMaxPct, $m.groupCommitAvgBatch, $r.drainSeconds)
    if ($i -lt $Runs) { Start-Sleep -Seconds $CooldownSeconds }
}
function Get-Stats($values) {
    $sorted = @($values | Where-Object { $null -ne $_ -and "$_" -ne '' } | ForEach-Object { [double]$_ } | Sort-Object)
    if ($sorted.Count -eq 0) { return $null }
    $median = if ($sorted.Count % 2) { $sorted[[math]::Floor($sorted.Count / 2)] } else { ($sorted[$sorted.Count / 2 - 1] + $sorted[$sorted.Count / 2]) / 2 }
    [ordered]@{ median = [math]::Round($median, 2); min = [math]::Round($sorted[0], 2); max = [math]::Round($sorted[-1], 2) }
}
$done = @($rows | Where-Object { -not $_.incomplete })
$summary = [ordered]@{ stamp = Get-Date -Format 'yyyyMMdd-HHmmss'; config = $config; runs = $rows
    passedRuns = @($rows | Where-Object pass).Count; totalRuns = $Runs
    started = Get-Stats ($done.started); acknowledged = Get-Stats ($done.acknowledged); ackWithin5s = Get-Stats ($done.ackWithin5s)
    p50Ms = Get-Stats ($done.p50Ms); p95Ms = Get-Stats ($done.p95Ms); p99Ms = Get-Stats ($done.p99Ms); lastAckAt = Get-Stats ($done.lastAckAt)
    dbCpuSecondsBurst = Get-Stats ($done.dbCpuSecondsBurst); dbCoresBurst = Get-Stats ($done.dbCoresBurst); dbCpuMeanActivePct = Get-Stats ($done.dbCpuMeanActivePct); drainSeconds = Get-Stats ($done.drainSeconds)
    lost = ($done | Measure-Object lost -Sum).Sum; duplicates = ($done | Measure-Object duplicates -Sum).Sum }
$out = Join-Path $results "burst-adr009-$Label-$($summary.stamp).json"
$summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $out -Encoding UTF8
Write-Output ("SUMMARY {0}: pass {1}/{2}; p95 median {3} ms [{4}..{5}]; ack<=5s median {6} [{7}..{8}]; started median {9} [{10}..{11}]; db cpu-seconds in burst {12} [{13}..{14}]" -f $Label,
    $summary.passedRuns, $Runs, $summary.p95Ms.median, $summary.p95Ms.min, $summary.p95Ms.max, $summary.ackWithin5s.median, $summary.ackWithin5s.min, $summary.ackWithin5s.max,
    $summary.started.median, $summary.started.min, $summary.started.max, $summary.dbCpuSecondsBurst.median, $summary.dbCpuSecondsBurst.min, $summary.dbCpuSecondsBurst.max)
Write-Output "Wrote $out"
