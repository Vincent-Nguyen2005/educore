param([int]$TenantBCount = 2000, [int]$Seconds = 10, [long]$CpuAffinityMask = 0)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Push-Location $root
try {
    dotnet build tests/EduCore.LoadTests/EduCore.LoadTests.csproj -c Release --no-restore | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Load runner build failed' }
    $tag = Get-Date -Format 'yyyyMMdd-HHmmss'
    $profilePath = Join-Path $root "results/noisy-neighbor-$tag.txt"
    "workload=A:100/$Seconds`s, B:$TenantBCount/$Seconds`s; same UTC start barrier" | Set-Content $profilePath
    $startAt = [DateTimeOffset]::UtcNow.AddSeconds(25).ToString('O')
    $jobs = @(
        (Start-Job -ArgumentList $root,$startAt,$Seconds,$CpuAffinityMask -ScriptBlock {
            param($workspace,$barrier,$duration,$mask)
            Set-Location $workspace
            $env:EDUCORE_LOAD_START_AT_UTC = $barrier
            try { & powershell -NoProfile -ExecutionPolicy Bypass -File tests/run-load-dotnet.ps1 -Count 100 -Seconds $duration -Tenant loadtest -NoBuild -CpuAffinityMask $mask; if ($LASTEXITCODE -ne 0) { throw 'Tenant A load failed' } }
            finally { Remove-Item Env:\EDUCORE_LOAD_START_AT_UTC -ErrorAction SilentlyContinue }
        }),
        (Start-Job -ArgumentList $root,$startAt,$TenantBCount,$Seconds,$CpuAffinityMask -ScriptBlock {
            param($workspace,$barrier,$count,$duration,$mask)
            Set-Location $workspace
            $env:EDUCORE_LOAD_START_AT_UTC = $barrier
            try { & powershell -NoProfile -ExecutionPolicy Bypass -File tests/run-load-dotnet.ps1 -Count $count -Seconds $duration -Tenant loadtest2 -NoBuild -CpuAffinityMask $mask; if ($LASTEXITCODE -ne 0) { throw 'Tenant B load failed' } }
            finally { Remove-Item Env:\EDUCORE_LOAD_START_AT_UTC -ErrorAction SilentlyContinue }
        })
    )
    while ($jobs | Where-Object State -eq 'Running') {
        $now = [DateTimeOffset]::UtcNow.ToString('O')
        $stats = docker stats --no-stream --format '{{.Name}} {{.CPUPerc}} {{.MemUsage}}' 2>$null | Where-Object { $_ -like 'educore-*' }
        $db = docker compose --env-file .env.dotnet -f compose.dotnet.yaml exec -T net-db psql -U postgres -d educore_net -tAc "SELECT state || ':' || count(*) FROM pg_stat_activity WHERE usename='educore_app' GROUP BY state ORDER BY state" 2>$null
        "[$now] stats: $($stats -join ' | ') db: $($db -join ' | ')" | Add-Content $profilePath
        Start-Sleep -Seconds 2
    }
    $jobs | Wait-Job | Out-Null
    $jobs | ForEach-Object { Receive-Job $_; if ($_.State -ne 'Completed') { throw "Load job $($_.Id) failed: $($_.State)" } }
    $jobs | Remove-Job
    "Profile: $profilePath"
} finally { Pop-Location }
