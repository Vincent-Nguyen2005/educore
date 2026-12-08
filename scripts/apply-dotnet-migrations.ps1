$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Push-Location $root
try {
    docker compose --env-file .env.dotnet -f compose.dotnet.yaml up -d --wait net-db | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot start .NET PostgreSQL' }
    $migrations = @(
        @{ File = '001_dotnet_shared_schema.sql'; Check = "SELECT to_regclass('public.students')" },
        @{ File = '002_academic_catalog.sql'; Check = "SELECT to_regclass('public.lecturers')" },
        @{ File = '003_exam_submission.sql'; Check = "SELECT to_regclass('public.exams')" },
        @{ File = '004_attempt_autosave.sql'; Check = "SELECT column_name FROM information_schema.columns WHERE table_name='exam_attempts' AND column_name='AnswerRevision'" },
        @{ File = '005_grading.sql'; Check = "SELECT to_regclass('public.grading_formulas')" },
        @{ File = '006_tenant_registry.sql'; Check = "SELECT to_regclass('public.tenant_registry')" },
        @{ File = '007_submission_hot_path.sql'; Check = "SELECT to_regprocedure('public.submit_exam(uuid,uuid,uuid,uuid,uuid,jsonb)')" },
        @{ File = '008_plugin_registry.sql'; Check = "SELECT to_regclass('public.plugin_catalog')" },
        @{ File = '009_admin_audit_log.sql'; Check = "SELECT to_regclass('public.admin_audit_log')" },
        @{ File = '010_submit_hot_path_index.sql'; Check = "SELECT to_regclass('public.questions_tenant_exam')" },
        @{ File = '011_submit_exam_lean.sql'; Check = "SELECT 1 FROM pg_proc WHERE proname = 'submit_exam' AND prosrc LIKE '%ON CONFLICT DO NOTHING%'" },
        @{ File = '012_class_sections.sql'; Check = "SELECT to_regclass('public.class_sections')" },
        @{ File = '013_learning.sql'; Check = "SELECT to_regclass('public.class_materials')" },
        @{ File = '014_formula_expression_plugin_manifest.sql'; Check = "SELECT column_name FROM information_schema.columns WHERE table_name='grading_formulas' AND column_name='Expression'" },
        @{ File = '015_load_test_runs.sql'; Check = "SELECT to_regclass('public.load_test_runs')" }
    )
    foreach ($migration in $migrations) {
        $found = docker compose --env-file .env.dotnet -f compose.dotnet.yaml exec -T net-db psql -U postgres -d educore_net -Atc $migration.Check
        if ($LASTEXITCODE -ne 0) { throw "Migration check failed for $($migration.File)" }
        if (-not $found) {
            Write-Output "Applying $($migration.File)"
            docker compose --env-file .env.dotnet -f compose.dotnet.yaml exec -T net-db psql -v ON_ERROR_STOP=1 -U postgres -d educore_net -f "/migrations/$($migration.File)"
            if ($LASTEXITCODE -ne 0) { throw "Migration failed: $($migration.File)" }
        }
    }
} finally { Pop-Location }
