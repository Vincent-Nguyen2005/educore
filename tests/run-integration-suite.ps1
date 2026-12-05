<#
  Runs every integration test, then restores the clean demo data of tenants a and b (tests create rows there to
  prove cross-tenant isolation; scripts/reset-demo-data.ps1 removes them). Load runs use tenant `loadtest` instead.
#>
param([string[]]$Skip = @())
$ErrorActionPreference = 'Stop'
$failed = @()
try {
    foreach ($test in Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'integration-*.ps1' | Sort-Object Name) {
        if ($Skip -contains $test.BaseName) { Write-Output "== SKIP $($test.Name)"; continue }
        Write-Output "== $($test.Name)"
        & powershell -NoProfile -ExecutionPolicy Bypass -File $test.FullName
        if ($LASTEXITCODE -ne 0) { $failed += $test.Name; Write-Output "FAIL $($test.Name) (exit $LASTEXITCODE)" } else { Write-Output "PASS $($test.Name)" }
    }
} finally {
    Write-Output '== reset demo data'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot '..\scripts\reset-demo-data.ps1') -SkipLoadTenants
}
if ($failed.Count -gt 0) { throw "Failed: $($failed -join ', ')" }
Write-Output 'ALL INTEGRATION TESTS PASSED'
