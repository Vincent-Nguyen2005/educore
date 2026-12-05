$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$fixture = & (Join-Path $PSScriptRoot 'setup-browser-exam.ps1')
$env:EDUCORE_BROWSER_FIXTURE = $fixture
try {
    Push-Location (Join-Path $root 'frontend')
    try {
        $raw = & node tests/browser-offline-quota.mjs
        if ($LASTEXITCODE -ne 0) { throw 'Offline quota browser test failed' }
    } finally { Pop-Location }
} finally { Remove-Item Env:\EDUCORE_BROWSER_FIXTURE -ErrorAction SilentlyContinue }
$result = $raw | ConvertFrom-Json
if ($result.offlineSeconds -lt 60 -or -not $result.quotaExceeded -or -not $result.draftRestored) { throw 'Offline/quota assertions failed' }
$query = 'SELECT (SELECT count(*) FROM public.exam_submissions WHERE "AttemptId"=''{0}''), (SELECT count(*) FROM public.submission_receipts WHERE "Id"=''{1}'')' -f $result.attemptId,$result.receiptId
$counts = ($query + ';') | docker exec -i neducore-net-db-1 psql -U postgres -d educore_net -tA
if ($LASTEXITCODE -ne 0) { throw 'PostgreSQL reconciliation failed' }
$parts = ($counts | Select-Object -Last 1) -split '\|'
$result | Add-Member -NotePropertyName submissions -NotePropertyValue ([int]$parts[0])
$result | Add-Member -NotePropertyName receipts -NotePropertyValue ([int]$parts[1])
$out = Join-Path $root "results/qa02-offline-quota-$(Get-Date -Format 'yyyyMMdd-HHmmss').json"
$result | ConvertTo-Json | Set-Content -LiteralPath $out
$result | ConvertTo-Json
if ($result.submissions -ne 1 -or $result.receipts -ne 1) { throw 'Submission or receipt count differs from one' }
