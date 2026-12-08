param([string]$Pattern = 'qa01-dotnet-8000-5-*.json', [string]$OutFile)
# Re-evaluates every recorded 8,000/5 s burst result under the ADR-009 primary criterion and the old criterion
# (now the secondary metric). Reads results/ recursively; a file without the needed fields is counted as "not evaluable".
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$rows = foreach ($f in Get-ChildItem (Join-Path $root 'results') -Recurse -Filter $Pattern | Sort-Object LastWriteTime) {
    $r = Get-Content -LiteralPath $f.FullName -Raw | ConvertFrom-Json
    $evaluable = $null -ne $r.requestsStartedWithinSchedule -and $null -ne $r.acknowledged -and $null -ne $r.lostAcknowledged -and $null -ne $r.duplicates
    $p95 = if ($null -ne $r.p95Ms) { [double]$r.p95Ms } else { [double]::PositiveInfinity }
    [pscustomobject]@{
        file = $f.FullName.Substring($root.Path.Length + 1); writtenAt = $f.LastWriteTime.ToString('yyyy-MM-dd HH:mm')
        started = $r.requestsStartedWithinSchedule; acknowledged = $r.acknowledged; ackWithin5s = $r.acknowledgedWithinSchedule
        p95Ms = $r.p95Ms; lost = $r.lostAcknowledged; duplicates = $r.duplicates; evaluable = $evaluable
        passNew = $evaluable -and $r.requestsStartedWithinSchedule -eq 8000 -and $r.acknowledged -eq 8000 -and $p95 -lt 1000 -and $r.lostAcknowledged -eq 0 -and $r.duplicates -eq 0
        # Fails ADR-009 only because some request started after the window (dispatcher timing), everything else passes.
        failOnlyStarted = $evaluable -and $r.requestsStartedWithinSchedule -lt 8000 -and $r.acknowledged -eq 8000 -and $p95 -lt 1000 -and $r.lostAcknowledged -eq 0 -and $r.duplicates -eq 0
        dispatchLagMsMax = $r.dispatchLagMsMax
        passOld = $evaluable -and $r.acknowledgedWithinSchedule -eq 8000 -and $p95 -lt 1000 -and $r.lostAcknowledged -eq 0 -and $r.duplicates -eq 0
        failReasons = (@(
            if ($r.requestsStartedWithinSchedule -ne 8000) { "started=$($r.requestsStartedWithinSchedule)" }
            if ($r.acknowledged -ne 8000) { "ack=$($r.acknowledged)" }
            if (-not ($p95 -lt 1000)) { "p95=$($r.p95Ms)" }
            if ($r.lostAcknowledged -ne 0) { "lost=$($r.lostAcknowledged)" }
            if ($r.duplicates -ne 0) { "dup=$($r.duplicates)" }) -join ' ')
    }
}
$rows = @($rows)
$rows | Format-Table writtenAt, started, acknowledged, ackWithin5s, p95Ms, lost, duplicates, passNew, passOld, failReasons -AutoSize | Out-String -Width 220
$summary = [ordered]@{
    criterionNew = 'ADR-009: started within 5 s = 8000, acknowledged = 8000, p95 < 1000 ms, lost = 0, duplicates = 0'
    criterionOld = 'acknowledged within 5 s = 8000, p95 < 1000 ms, lost = 0, duplicates = 0'
    files = $rows.Count; evaluable = @($rows | Where-Object evaluable).Count
    passNew = @($rows | Where-Object passNew).Count; failNew = @($rows | Where-Object { $_.evaluable -and -not $_.passNew }).Count
    failOnlyStarted = @($rows | Where-Object failOnlyStarted).Count
    failOnlyStartedRuns = @($rows | Where-Object failOnlyStarted | ForEach-Object { "$($_.file) started=$($_.started) lagMax=$($_.dispatchLagMsMax)" })
    passOld = @($rows | Where-Object passOld).Count; failOld = @($rows | Where-Object { $_.evaluable -and -not $_.passOld }).Count
    runs = $rows
}
"SUMMARY files=$($summary.files) evaluable=$($summary.evaluable) new: pass=$($summary.passNew) fail=$($summary.failNew) (fail only on started<8000: $($summary.failOnlyStarted)) | old: pass=$($summary.passOld) fail=$($summary.failOld)"
$summary.failOnlyStartedRuns | ForEach-Object { "  ONLY_STARTED $_" }
if ($OutFile) { $summary | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $OutFile -Encoding UTF8; "Wrote $OutFile" }
