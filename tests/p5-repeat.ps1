param([int]$Runs = 3, [long]$CpuAffinityMask = 0xF00, [switch]$SkipBurst, [switch]$SkipNoisy, [int]$CooldownSeconds = 20)
# P5: repeat QA-01 8,000/5s and the noisy-neighbour benchmark $Runs times with the load generator limited to the CPUs in
# $CpuAffinityMask (default 0xF00 = logical CPUs 8-11 of 12) at BelowNormal priority. Reports median and min/max.
# Primary criterion (ADR-009): 8,000 started within 5 s, 8,000 ACK, p95 < 1 s, 0 lost, 0 duplicates; ACK within 5 s is secondary. Local stack + loadtest tenants only.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$results = Join-Path $root 'results'
dotnet build (Join-Path $root 'tests/EduCore.LoadTests/EduCore.LoadTests.csproj') -c Release --no-restore -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'load test build failed' }

function Get-NewResult([string]$Pattern, [datetime]$Since) {
    Get-ChildItem $results -Filter $Pattern | Where-Object { $_.LastWriteTime -gt $Since } | Sort-Object LastWriteTime | Select-Object -Last 1 |
        ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json | Add-Member -NotePropertyName file -NotePropertyValue $_.Name -PassThru }
}
function Invoke-Quiet([scriptblock]$Block) {
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { & $Block 2>&1 | Out-Null } finally { $ErrorActionPreference = $old }
}
function Get-Stats([double[]]$Values) {
    $sorted = @($Values | Sort-Object)
    if ($sorted.Count -eq 0) { return $null }
    $median = if ($sorted.Count % 2) { $sorted[[math]::Floor($sorted.Count / 2)] } else { ($sorted[$sorted.Count / 2 - 1] + $sorted[$sorted.Count / 2]) / 2 }
    return [ordered]@{ median = [math]::Round($median, 2); min = [math]::Round($sorted[0], 2); max = [math]::Round($sorted[-1], 2); values = $sorted }
}

$burst = @()
if (-not $SkipBurst) {
    for ($i = 1; $i -le $Runs; $i++) {
        $since = Get-Date
        Write-Output "burst run $i/$Runs (8000/5s, loadgen mask 0x$('{0:X}' -f $CpuAffinityMask))"
        Invoke-Quiet { & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tests/run-load-dotnet.ps1') -Count 8000 -Seconds 5 -Tenant loadtest -NoBuild -CpuAffinityMask $CpuAffinityMask }
        $r = Get-NewResult 'qa01-dotnet-8000-5-*.json' $since
        if (-not $r) { Write-Output "  burst run $i produced no result file; recorded as incomplete"; $burst += [pscustomobject]@{ run = $i; incomplete = $true; pass = $false }; continue }
        # ADR-009 primary criterion; the old "8000 ACK within 5 s" is kept as the secondary metric.
        $pass = $r.requestsStartedWithinSchedule -eq 8000 -and $r.acknowledged -eq 8000 -and $r.p95Ms -lt 1000 -and $r.lostAcknowledged -eq 0 -and $r.duplicates -eq 0
        $passOld = $r.acknowledgedWithinSchedule -eq 8000 -and $r.p95Ms -lt 1000 -and $r.lostAcknowledged -eq 0 -and $r.duplicates -eq 0
        $burst += [pscustomobject]@{ run = $i; file = $r.file; startedWithin5s = $r.requestsStartedWithinSchedule; ackWithin5s = $r.acknowledgedWithinSchedule; acknowledged = $r.acknowledged; p95Ms = $r.p95Ms
            lost = $r.lostAcknowledged; duplicates = $r.duplicates; errors = $r.errors; pass = $pass; passOldCriterion = $passOld }
        Write-Output ("  started<=5s {0}, ack {1}, p95 {2} ms, lost {3}, dup {4} -> {5}; secondary ack<=5s {6}" -f $r.requestsStartedWithinSchedule, $r.acknowledged, $r.p95Ms, $r.lostAcknowledged, $r.duplicates, $(if ($pass) { 'PASS' } else { 'FAIL' }), $r.acknowledgedWithinSchedule)
        Start-Sleep -Seconds $CooldownSeconds
    }
}

$noisy = @()
if (-not $SkipNoisy) {
    for ($i = 1; $i -le $Runs; $i++) {
        Write-Output "noisy run $i/${Runs}: A alone (100/10s)"
        $since = Get-Date
        Invoke-Quiet { & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tests/run-load-dotnet.ps1') -Count 100 -Seconds 10 -Tenant loadtest -NoBuild -CpuAffinityMask $CpuAffinityMask }
        $alone = Get-NewResult 'qa01-dotnet-100-10-*.json' $since
        Start-Sleep -Seconds 10
        Write-Output "noisy run $i/${Runs}: A 100/10s + B 2000/10s"
        $since = Get-Date
        Invoke-Quiet { & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tests/benchmark-noisy-neighbor.ps1') -CpuAffinityMask $CpuAffinityMask }
        $withB = Get-NewResult 'qa01-dotnet-100-10-*.json' $since
        $b = Get-NewResult 'qa01-dotnet-2000-10-*.json' $since
        if (-not $alone -or -not $withB -or -not $b) {
            Write-Output "  noisy run $i is missing a result file (alone=$([bool]$alone) withB=$([bool]$withB) b=$([bool]$b)); recorded as incomplete"
            $noisy += [pscustomobject]@{ run = $i; incomplete = $true; aloneFile = $alone.file; withBFile = $withB.file; bFile = $b.file }
            continue
        }
        $ratio = if ($alone.p95Ms -gt 0) { [math]::Round($withB.p95Ms / $alone.p95Ms, 2) } else { $null }
        $noisy += [pscustomobject]@{ run = $i; aloneFile = $alone.file; withBFile = $withB.file; bFile = $b.file
            aAloneP95Ms = $alone.p95Ms; aWithBP95Ms = $withB.p95Ms; ratio = $ratio; aAckWithin10s = $withB.acknowledgedWithinSchedule
            bAck = $b.acknowledged; bP95Ms = $b.p95Ms; lost = $alone.lostAcknowledged + $withB.lostAcknowledged + $b.lostAcknowledged
            duplicates = $alone.duplicates + $withB.duplicates + $b.duplicates }
        Write-Output ("  A alone p95 {0} ms, A with B p95 {1} ms, ratio {2}x, B ack {3}" -f $alone.p95Ms, $withB.p95Ms, $ratio, $b.acknowledged)
        Start-Sleep -Seconds $CooldownSeconds
    }
}

$summary = [ordered]@{
    stamp = Get-Date -Format 'yyyyMMdd-HHmmss'; runs = $Runs; loadGeneratorAffinityMask = ('0x{0:X}' -f $CpuAffinityMask); loadGeneratorPriority = 'BelowNormal'
    host = [ordered]@{ logicalCpus = [Environment]::ProcessorCount }
    burst = [ordered]@{ criteria = 'ADR-009: 8000 started within 5 s, 8000 ACK, p95 < 1000 ms, 0 lost, 0 duplicates (secondary: ACK within 5 s)'; runs = $burst
        ackWithin5s = (Get-Stats ($burst | Where-Object { -not $_.incomplete } | ForEach-Object { [double]$_.ackWithin5s })); p95Ms = (Get-Stats ($burst | Where-Object { -not $_.incomplete } | ForEach-Object { [double]$_.p95Ms }))
        passedRuns = @($burst | Where-Object pass).Count; passedRunsOldCriterion = @($burst | Where-Object passOldCriterion).Count }
    noisyNeighbor = [ordered]@{ runs = $noisy
        aAloneP95Ms = (Get-Stats ($noisy | Where-Object { -not $_.incomplete } | ForEach-Object { [double]$_.aAloneP95Ms })); aWithBP95Ms = (Get-Stats ($noisy | Where-Object { -not $_.incomplete } | ForEach-Object { [double]$_.aWithBP95Ms }))
        ratio = (Get-Stats ($noisy | Where-Object { -not $_.incomplete } | ForEach-Object { [double]$_.ratio })) }
}
$json = $summary | ConvertTo-Json -Depth 8
$out = Join-Path $results "p5-repeat-$($summary.stamp).json"
$json | Set-Content -LiteralPath $out -Encoding UTF8
$json
Write-Output "Wrote $out"
