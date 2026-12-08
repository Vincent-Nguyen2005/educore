<#
  Runs every integration test, then restores the clean demo data of tenants a and b (tests create rows there to
  prove cross-tenant isolation; scripts/reset-demo-data.ps1 removes them). Load runs use tenant `loadtest` instead.
#>
param([string[]]$Skip = @(), [string]$LogDir = '')
$ErrorActionPreference = 'Stop'
$failed = @()
if ($LogDir) { New-Item -ItemType Directory -Force $LogDir | Out-Null }
try {
    foreach ($test in Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'integration-*.ps1' | Sort-Object Name) {
        if ($Skip -contains $test.BaseName) { Write-Output "== SKIP $($test.Name)"; continue }
        # The worker fault test injects a crash at one checkpoint per run; run both checkpoints.
        $variants = if ($test.BaseName -eq 'integration-worker-fault-dotnet') { @('BeforeCommit', 'AfterCommitBeforeAck') } else { @('') }
        foreach ($stage in $variants) {
            $extra = if ($stage) { @('-Stage', $stage) } else { @() }
            $label = ($test.Name + ' ' + ($extra -join ' ')).Trim()
            Write-Output "== $label"
            # Each test writes through its own pipe (docker compose inside some tests rewrites a shared redirected handle).
            $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
            $output = & powershell -NoProfile -ExecutionPolicy Bypass -File $test.FullName @extra 2>&1 | ForEach-Object { "$_" }
            $code = $LASTEXITCODE
            $ErrorActionPreference = $old
            if ($LogDir) { $output | Set-Content -LiteralPath (Join-Path $LogDir (($label -replace '[^\w.-]+', '_') + '.log')) -Encoding UTF8 }
            $output | Where-Object { $_ -match '^(PASS|FAIL)|PASS:|FAIL:' } | ForEach-Object { Write-Output "    $_" }
            $global:LASTEXITCODE = $code
            if ($LASTEXITCODE -ne 0) { $failed += $label; Write-Output "FAIL $label (exit $LASTEXITCODE)" } else { Write-Output "PASS $label" }
        }
    }
} finally {
    Write-Output '== reset demo data'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot '..\scripts\reset-demo-data.ps1') -SkipLoadTenants
}
if ($failed.Count -gt 0) { throw "Failed: $($failed -join ', ')" }
Write-Output 'ALL INTEGRATION TESTS PASSED'
