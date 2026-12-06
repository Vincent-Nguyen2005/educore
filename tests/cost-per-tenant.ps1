param([int]$Seconds = 60, [int]$ActivePerTenant = 20, [int]$StudentsPerTenant = 200, [int]$ExtraTenants = 10, [switch]$KeepTenants)
# P4 cost per tenant (local Docker stack only, never production).
#  Phase A: the 2 demo tenants (a, b) under light background load (ActivePerTenant students syncing every 5 s).
#  Phase B: + ExtraTenants small tenants (StudentsPerTenant students each) provisioned into the same shared schema,
#           all 12 tenants under the same per-tenant background load.
#  docker stats (CPU / memory per container) and PostgreSQL metrics are sampled in both phases.
#  Probes for the database-per-tenant comparison: memory per idle PostgreSQL connection, and the size and migration
#  time of one extra database with the full schema (what each tenant would cost in a database-per-tenant design).
# Writes results/cost-per-tenant-<stamp>.json. Extra tenants and their rows are removed at the end (unless -KeepTenants).
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$envPath = Join-Path $root '.env.dotnet'
$values = @{}
Get-Content -LiteralPath $envPath | ForEach-Object { $p = $_ -split '=', 2; if ($p.Count -eq 2) { $values[$p[0]] = $p[1] } }
$env:EDUCORE_LOAD_DB_PASSWORD = $values.POSTGRES_ADMIN_PASSWORD
$env:EDUCORE_LOAD_JWT_KEY = $values.JWT_KEY
$project = Join-Path $root 'tests/EduCore.LoadTests/EduCore.LoadTests.csproj'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$work = Join-Path $root "results/cost-$stamp"
New-Item -ItemType Directory -Force $work | Out-Null
$extra = 1..$ExtraTenants | ForEach-Object { 'cost{0:D2}' -f $_ }

function Invoke-Psql([string]$Sql, [string]$Database = 'educore_net') {
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $out = $Sql | docker exec -i educore-net-db-1 psql -U postgres -d $Database -At -v ON_ERROR_STOP=1 2>&1 } finally { $ErrorActionPreference = $old }
    if ($LASTEXITCODE -ne 0) { throw "psql failed: $out" }
    return $out
}
function ConvertTo-MiB([string]$text) {
    if ($text -match '^([\d.]+)\s*([KMG]i?B)') {
        $n = [double]$Matches[1]
        switch -Regex ($Matches[2]) { '^K' { return $n / 1024 } '^M' { return $n } '^G' { return $n * 1024 } }
    }
    return 0
}
function Get-StatsSample {
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $lines = docker stats --no-stream --format '{{.Name}}|{{.CPUPerc}}|{{.MemUsage}}' 2>$null } finally { $ErrorActionPreference = $old }
    foreach ($line in $lines) {
        $parts = $line -split '\|'
        if ($parts.Count -lt 3) { continue }
        [pscustomobject]@{ name = $parts[0] -replace '^educore-' -replace '-1$'; cpu = [double]($parts[1].TrimEnd('%')); memMiB = (ConvertTo-MiB ($parts[2] -split '/')[0].Trim()) }
    }
}
function Measure-Phase([string]$Name, [string[]]$Slugs) {
    Write-Host "== phase $Name ($($Slugs.Count) tenants)"
    $idle = @(1..3 | ForEach-Object { Get-StatsSample })
    $statsPath = Join-Path $work "$Name.stats.txt"
    $job = Start-Job -ArgumentList $statsPath -ScriptBlock {
        param($path)
        while ($true) { docker stats --no-stream --format '{{.Name}}|{{.CPUPerc}}|{{.MemUsage}}' 2>$null | Add-Content -LiteralPath $path }
    }
    try {
        $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
        $load = dotnet run --project $project -c Release --no-build -- background $Seconds $ActivePerTenant ($Slugs -join ',') 2>&1
        $ErrorActionPreference = $old
        $loadJson = ($load | Where-Object { $_ -like '{*' } | Select-Object -Last 1) | ConvertFrom-Json
    } finally { Stop-Job $job; Remove-Job $job -Force }
    $busy = foreach ($line in (Get-Content -LiteralPath $statsPath)) {
        $parts = $line -split '\|'
        if ($parts.Count -ge 3) { [pscustomobject]@{ name = $parts[0] -replace '^educore-' -replace '-1$'; cpu = [double]($parts[1].TrimEnd('%')); memMiB = (ConvertTo-MiB ($parts[2] -split '/')[0].Trim()) } }
    }
    $containers = @{}
    foreach ($group in ($busy | Group-Object name)) {
        $idleRows = @($idle | Where-Object { $_.name -eq $group.Name })
        $containers[$group.Name] = [ordered]@{
            idleMemMiB = [math]::Round((($idleRows | Measure-Object memMiB -Average).Average), 1)
            idleCpuPct = [math]::Round((($idleRows | Measure-Object cpu -Average).Average), 2)
            loadMemMiB = [math]::Round((($group.Group | Measure-Object memMiB -Average).Average), 1)
            loadCpuPct = [math]::Round((($group.Group | Measure-Object cpu -Average).Average), 2)
            loadCpuPctMax = [math]::Round((($group.Group | Measure-Object cpu -Maximum).Maximum), 2)
            samples = $group.Count
        }
    }
    $pg = Invoke-Psql @"
SELECT json_build_object(
  'connectionsTotal', (SELECT count(*) FROM pg_stat_activity WHERE datname = 'educore_net'),
  'connectionsApp', (SELECT count(*) FROM pg_stat_activity WHERE datname = 'educore_net' AND usename = 'educore_app'),
  'databaseMiB', round(pg_database_size('educore_net') / 1048576.0, 2),
  'tenantsActive', (SELECT count(*) FROM public.tenant_registry WHERE "State" = 'Active'),
  'schemas', (SELECT count(*) FROM pg_namespace WHERE nspname NOT LIKE 'pg_%' AND nspname <> 'information_schema'),
  'databases', (SELECT count(*) FROM pg_database WHERE NOT datistemplate),
  'sharedBuffers', current_setting('shared_buffers'), 'maxConnections', current_setting('max_connections'))
"@
    $sum = { param($key) [math]::Round((($containers.Values | ForEach-Object { $_[$key] }) | Measure-Object -Sum).Sum, 1) }
    return [ordered]@{ name = $Name; tenants = $Slugs.Count; load = $loadJson; postgres = (($pg | Select-Object -Last 1) | ConvertFrom-Json)
        totals = [ordered]@{ idleMemMiB = (& $sum 'idleMemMiB'); loadMemMiB = (& $sum 'loadMemMiB'); loadCpuPct = (& $sum 'loadCpuPct') }; containers = $containers }
}

try {
    dotnet build $project -c Release --no-restore -v q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'load test build failed' }
    $phaseA = Measure-Phase 'A-2-tenants' @('a', 'b')

    # Provision the extra small tenants into the shared schema (same path as a real onboarding), then seed students.
    $provisionWatch = [Diagnostics.Stopwatch]::StartNew()
    foreach ($slug in $extra) {
        $exists = Invoke-Psql "SELECT 1 FROM public.tenant_registry WHERE ""Slug"" = '$slug'"
        if (-not $exists) {
            $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
            & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'scripts/provision-tenant.ps1') -Slug $slug -AdminEmail "admin@$slug.example.test" 2>&1 | Out-Null
            $ErrorActionPreference = $old
            if ($LASTEXITCODE -ne 0) { throw "provisioning $slug failed" }
        }
        $null = Invoke-Psql @"
INSERT INTO public.students ("TenantId","Id","StudentNumber","FullName")
SELECT r."Id", gen_random_uuid(), 'COST-' || n, 'Sinh viên ' || n FROM public.tenant_registry r, generate_series(1, $StudentsPerTenant) n
WHERE r."Slug" = '$slug' AND NOT EXISTS (SELECT 1 FROM public.students s WHERE s."TenantId" = r."Id" AND s."StudentNumber" = 'COST-' || n);
INSERT INTO public.app_users ("TenantId","Id","Email","PasswordHash","Role","Active","StudentId")
SELECT s."TenantId", gen_random_uuid(), lower(s."StudentNumber") || '@$slug.example.test', 'cost-test-disabled', 'Student', true, s."Id"
FROM public.students s JOIN public.tenant_registry r ON r."Id" = s."TenantId"
WHERE r."Slug" = '$slug' AND s."StudentNumber" LIKE 'COST-%' AND NOT EXISTS (SELECT 1 FROM public.app_users u WHERE u."TenantId" = s."TenantId" AND u."StudentId" = s."Id");
"@
    }
    $provisionSeconds = [math]::Round($provisionWatch.Elapsed.TotalSeconds, 1)
    # Wait until the API's tenant catalog (refreshed every 5 s) resolves the last new tenant.
    $deadline = (Get-Date).AddSeconds(60)
    do {
        try { $known = (Invoke-WebRequest -UseBasicParsing -Uri 'http://127.0.0.1:8082/api/auth/sso/config' -Headers @{ 'X-Tenant-Slug' = $extra[-1] }).StatusCode -eq 200 } catch { $known = $false }
        if (-not $known) { Start-Sleep -Seconds 1 }
    } while (-not $known -and (Get-Date) -lt $deadline)
    if (-not $known) { throw "API did not pick up tenant $($extra[-1])" }
    $phaseB = Measure-Phase "B-$(2 + $ExtraTenants)-tenants" (@('a', 'b') + $extra)

    # Probe 1: PostgreSQL memory per idle connection (unpooled backends opened from the host).
    $before = (Get-StatsSample | Where-Object { $_.name -eq 'net-db' }).memMiB
    $holder = Start-Process -FilePath 'dotnet' -ArgumentList @('run', '--project', $project, '-c', 'Release', '--no-build', '--', 'idle-connections', '50', '25') -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 12
    $during = (Get-StatsSample | Where-Object { $_.name -eq 'net-db' }).memMiB
    $openNow = [int](Invoke-Psql "SELECT count(*) FROM pg_stat_activity WHERE usename = 'postgres' AND datname = 'educore_net'" | Select-Object -Last 1)
    $holder.WaitForExit()
    $perConnection = [math]::Round(($during - $before) / 50, 2)

    # Probe 2: one extra database with the full schema = the fixed cost of one tenant in database-per-tenant.
    $null = Invoke-Psql 'DROP DATABASE IF EXISTS cost_probe'
    $null = Invoke-Psql 'CREATE DATABASE cost_probe'
    $migrationWatch = [Diagnostics.Stopwatch]::StartNew()
    $files = @(Get-ChildItem (Join-Path $root 'database/migrations') -Filter '*.sql' | Sort-Object Name)
    foreach ($file in $files) {
        $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
        $out = docker exec educore-net-db-1 psql -q -v ON_ERROR_STOP=1 -U postgres -d cost_probe -f "/migrations/$($file.Name)" 2>&1
        $ErrorActionPreference = $old
        if ($LASTEXITCODE -ne 0) { throw "migration $($file.Name) failed on probe database: $out" }
    }
    $migrationSeconds = [math]::Round($migrationWatch.Elapsed.TotalSeconds, 2)
    $probeSize = [math]::Round([double](Invoke-Psql "SELECT pg_database_size('cost_probe')" | Select-Object -Last 1) / 1048576, 2)
    $null = Invoke-Psql 'DROP DATABASE cost_probe'

    $deltaMem = [math]::Round($phaseB.totals.loadMemMiB - $phaseA.totals.loadMemMiB, 1)
    $deltaCpu = [math]::Round($phaseB.totals.loadCpuPct - $phaseA.totals.loadCpuPct, 2)
    $deltaIdle = [math]::Round($phaseB.totals.idleMemMiB - $phaseA.totals.idleMemMiB, 1)
    $deltaDb = [math]::Round($phaseB.postgres.databaseMiB - $phaseA.postgres.databaseMiB, 2)
    $result = [ordered]@{
        stamp = $stamp; seconds = $Seconds; activePerTenant = $ActivePerTenant; studentsPerExtraTenant = $StudentsPerTenant; extraTenants = $ExtraTenants
        phases = @($phaseA, $phaseB); provisioningSecondsForExtraTenants = $provisionSeconds
        marginalPerTenant = [ordered]@{
            note = 'difference phase B - phase A divided by the number of extra tenants; noise of docker stats sampling applies'
            loadMemMiB = [math]::Round($deltaMem / $ExtraTenants, 2); idleMemMiB = [math]::Round($deltaIdle / $ExtraTenants, 2)
            loadCpuPct = [math]::Round($deltaCpu / $ExtraTenants, 3); databaseMiB = [math]::Round($deltaDb / $ExtraTenants, 3)
            extraPostgresConnections = $phaseB.postgres.connectionsApp - $phaseA.postgres.connectionsApp; extraMigrationsToRun = 0
        }
        databasePerTenantProbe = [ordered]@{
            idleConnectionsOpened = 50; connectionsSeen = $openNow; postgresMemPerIdleConnectionMiB = $perConnection
            emptySchemaDatabaseMiB = $probeSize; migrationFiles = $files.Count; fullMigrationSecondsPerDatabase = $migrationSeconds
        }
    }
    $json = $result | ConvertTo-Json -Depth 8
    $out = Join-Path $root "results/cost-per-tenant-$stamp.json"
    $json | Set-Content -LiteralPath $out -Encoding UTF8
    $json
    Write-Output "Wrote $out"
} finally {
    if (-not $KeepTenants) {
        # Remove the extra tenants completely (rows in every tenant table, then the registry entry and local secrets).
        $list = ($extra | ForEach-Object { "'$_'" }) -join ','
        $null = Invoke-Psql @"
DO `$`$
DECLARE ids uuid[]; r record; pass int; failed int;
BEGIN
  SELECT array_agg("Id") INTO ids FROM public.tenant_registry WHERE "Slug" IN ($list);
  IF ids IS NULL THEN RETURN; END IF;
  FOR pass IN 1..12 LOOP
    failed := 0;
    FOR r IN SELECT c.table_name, c.column_name FROM information_schema.columns c JOIN information_schema.tables t USING (table_schema, table_name)
             WHERE c.table_schema = 'public' AND t.table_type = 'BASE TABLE' AND c.column_name IN ('TenantId', 'tenant_id') AND c.table_name <> 'tenant_registry' LOOP
      BEGIN
        EXECUTE format('DELETE FROM public.%I WHERE %I = ANY(`$1)', r.table_name, r.column_name) USING ids;
      EXCEPTION WHEN foreign_key_violation THEN failed := failed + 1;
      END;
    END LOOP;
    EXIT WHEN failed = 0;
  END LOOP;
  DELETE FROM public.tenant_registry WHERE "Id" = ANY(ids);
END `$`$;
"@
        $kept = Get-Content -LiteralPath $envPath | Where-Object { $_ -notmatch '^TENANT_COST\d+_ADMIN_PASSWORD=' }
        Set-Content -LiteralPath $envPath -Value $kept -Encoding ASCII
        Write-Output "Removed extra tenants: $($extra -join ', ')"
    }
    Remove-Item Env:\EDUCORE_LOAD_DB_PASSWORD, Env:\EDUCORE_LOAD_JWT_KEY -ErrorAction SilentlyContinue
}
