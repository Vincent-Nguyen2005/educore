using Npgsql;

const string tenantA = "11111111-1111-4111-8111-111111111111";
const string tenantB = "22222222-2222-4222-8222-222222222222";
var password = Environment.GetEnvironmentVariable("EDUCORE_RLS_TEST_PASSWORD")
    ?? throw new InvalidOperationException("EDUCORE_RLS_TEST_PASSWORD is required");
var builder = new NpgsqlConnectionStringBuilder
{
    Host = "127.0.0.1", Port = 5434, Database = "educore_net", Username = "educore_app",
    Password = password, MaxPoolSize = 2, MinPoolSize = 0
};
await using var source = NpgsqlDataSource.Create(builder.ConnectionString);
var marker = $"rls-{Guid.NewGuid():N}";
var aId = Guid.NewGuid();
var bId = Guid.NewGuid();
var passed = new List<string>();

async Task<T> InTenant<T>(string tenantId, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> action, bool commit = false)
{
    await using var connection = await source.OpenConnectionAsync();
    await using var tx = await connection.BeginTransactionAsync();
    await using (var set = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true)", connection, tx))
    {
        set.Parameters.AddWithValue("tenant", tenantId);
        await set.ExecuteNonQueryAsync();
    }
    var result = await action(connection, tx);
    if (commit) await tx.CommitAsync();
    else await tx.RollbackAsync();
    return result;
}

async Task<long> Scalar(NpgsqlConnection connection, NpgsqlTransaction? tx, string sql)
{
    await using var cmd = new NpgsqlCommand(sql, connection, tx);
    return Convert.ToInt64(await cmd.ExecuteScalarAsync());
}

void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    passed.Add(message);
}

async Task<bool> Rejected(string tenantId, string sql)
{
    try
    {
        await InTenant(tenantId, async (c, tx) =>
        {
            await using var cmd = new NpgsqlCommand(sql, c, tx);
            await cmd.ExecuteNonQueryAsync();
            return true;
        });
        return false;
    }
    catch (PostgresException ex) when (ex.SqlState is "42501" or "23514") { return true; }
}

try
{
    await using (var c = await source.OpenConnectionAsync())
    {
        await using var role = new NpgsqlCommand("SELECT current_user = 'educore_app' AND NOT rolsuper AND NOT rolbypassrls FROM pg_roles WHERE rolname = current_user", c);
        Check(await role.ExecuteScalarAsync() is true, "unprivileged application role");
        await using var protectedTables = new NpgsqlCommand($"""
            SELECT count(*) FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relname IN ({string.Join(',', TenantTables.All.Select(t => $"'{t}'"))})
              AND c.relrowsecurity AND c.relforcerowsecurity
              AND c.relowner <> (SELECT oid FROM pg_roles WHERE rolname = current_user)
              AND (SELECT count(DISTINCT p.polcmd) FROM pg_policy p WHERE p.polrelid = c.oid
                   AND p.polcmd IN ('r','a','w','d')) = 4
            """, c);
        Check(Convert.ToInt32(await protectedTables.ExecuteScalarAsync()) == TenantTables.All.Length, $"all {TenantTables.All.Length} tenant tables FORCE RLS with four operation policies and different owner");
        await using var tenantColumns = new NpgsqlCommand($"""
            SELECT count(DISTINCT table_name) FROM information_schema.columns WHERE table_schema = 'public'
              AND table_name IN ({string.Join(',', TenantTables.All.Select(t => $"'{t}'"))}) AND column_name IN ('TenantId','tenant_id')
            """, c);
        Check(Convert.ToInt32(await tenantColumns.ExecuteScalarAsync()) == TenantTables.All.Length, "every tenant table carries a tenant id column");
        try
        {
            await using var forbiddenCatalogWrite = new NpgsqlCommand("INSERT INTO public.tenant_registry (\"Id\",\"Slug\",\"State\") VALUES (gen_random_uuid(),'forbidden-test','Active')", c);
            await forbiddenCatalogWrite.ExecuteNonQueryAsync();
            throw new Exception("Application role can modify tenant registry");
        }
        catch (PostgresException ex) when (ex.SqlState == "42501") { passed.Add("application role cannot provision tenants"); }
        await using var tenantFks = new NpgsqlCommand("""
            SELECT count(*) FROM pg_constraint WHERE contype = 'f' AND connamespace = 'public'::regnamespace
              AND conname IN ('app_users_student_fk', 'questions_TenantId_ExamId_fkey',
                'exam_attempts_TenantId_ExamId_fkey', 'exam_attempts_TenantId_StudentId_fkey',
                'exam_submissions_TenantId_AttemptId_fkey', 'exam_submissions_TenantId_StudentId_fkey',
                'submission_receipts_TenantId_SubmissionId_fkey', 'submission_outbox_TenantId_ReceiptId_fkey')
            """, c);
        Check(Convert.ToInt32(await tenantFks.ExecuteScalarAsync()) == 8, "all exam relations use tenant-scoped foreign keys");
        await using var missing = new NpgsqlCommand("SELECT count(*) FROM public.students", c);
        Check(Convert.ToInt64(await missing.ExecuteScalarAsync()) == 0, "missing context hides rows");
    }

    foreach (var (tenant, id, suffix) in new[] { (tenantA, aId, "A"), (tenantB, bId, "B") })
        await InTenant(tenant, async (c, tx) =>
        {
            await using var insert = new NpgsqlCommand("INSERT INTO public.students (\"TenantId\", \"Id\", \"StudentNumber\", \"FullName\") VALUES (@tenant, @id, @number, @name)", c, tx);
            insert.Parameters.AddWithValue("tenant", Guid.Parse(tenant));
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("number", marker + suffix);
            insert.Parameters.AddWithValue("name", marker + suffix);
            await insert.ExecuteNonQueryAsync();
            return true;
        }, commit: true);

    var pidA = await InTenant(tenantA, async (c, tx) =>
    {
        Check(await Scalar(c, tx, "SELECT count(*) FROM public.grading_formulas WHERE \"TenantId\" = '22222222-2222-4222-8222-222222222222'") == 0, "grading formulas cannot be read across tenants");
        Check(await Scalar(c, tx, "SELECT count(*) FROM public.tenant_plugins WHERE \"TenantId\" = '22222222-2222-4222-8222-222222222222'") == 0, "plugin installations cannot be read across tenants");
        Check(await Scalar(c, tx, "SELECT count(*) FROM public.plugin_deliveries WHERE \"TenantId\" = '22222222-2222-4222-8222-222222222222'") == 0, "plugin deliveries cannot be read across tenants");
        Check(await Scalar(c, tx, "SELECT count(*) FROM public.plugin_audit WHERE \"TenantId\" = '22222222-2222-4222-8222-222222222222'") == 0, "plugin audit cannot be read across tenants");
        Check(await Scalar(c, tx, "SELECT count(*) FROM public.admin_audit_log WHERE tenant_id = '22222222-2222-4222-8222-222222222222'") == 0, "admin audit log cannot be read across tenants");
        Check(await Scalar(c, tx, "SELECT count(*) FROM public.admin_audit_log WHERE tenant_id <> current_tenant_id()") == 0, "admin audit log only exposes the current tenant");
        Check(await Scalar(c, tx, "SELECT count(*) FROM public.load_test_runs WHERE tenant_id <> current_tenant_id()") == 0, "load test runs only expose the current tenant");
        foreach (var table in TenantTables.SnakeCase)
            Check(await Scalar(c, tx, $"SELECT count(*) FROM public.{table} WHERE tenant_id = '{tenantB}'") == 0, $"{table} cannot be read across tenants");
        Check(await Scalar(c, tx, "SELECT count(*) FROM public.students WHERE \"TenantId\" = '22222222-2222-4222-8222-222222222222'") == 0, "raw SELECT cannot see B");
        Check(await Scalar(c, tx, "SELECT count(*) FROM public.students") >= 1, "raw SELECT sees A");
        Check(await Scalar(c, tx, "UPDATE public.students SET \"FullName\" = 'temporary' RETURNING 1") >= 1, "UPDATE own row without WHERE");
        Check(await Scalar(c, tx, $"""
            WITH exam AS (
              INSERT INTO public.exams ("TenantId", "Id", "Title", "OpensAt", "ClosesAt")
              VALUES ('{tenantA}', gen_random_uuid(), 'RLS test', now(), now() + interval '1 hour')
              RETURNING "TenantId", "Id"
            )
            INSERT INTO public.questions ("TenantId", "Id", "ExamId", "Prompt")
            SELECT "TenantId", gen_random_uuid(), "Id", 'RLS test' FROM exam RETURNING 1
            """) == 1, "test question inserted under A context");
        Check(await Scalar(c, tx, "DELETE FROM public.questions RETURNING 1") >= 1, "DELETE questions without WHERE only reaches A");
        return await Scalar(c, tx, "SELECT pg_backend_pid()");
    });
    var pidB = await InTenant(tenantB, async (c, tx) =>
    {
        Check(await Scalar(c, tx, $"SELECT count(*) FROM public.students WHERE \"Id\" = '{bId}'") == 1, "B survives A UPDATE/DELETE rollback");
        Check(await Scalar(c, tx, $"SELECT count(*) FROM public.students WHERE \"Id\" = '{aId}'") == 0, "B cannot see A");
        return await Scalar(c, tx, "SELECT pg_backend_pid()");
    });
    Check(pidA == pidB, "same physical connection reused A then B");
    await using (var c = await source.OpenConnectionAsync())
    {
        Check(await Scalar(c, null, "SELECT count(*) FROM public.students") == 0, "pooled connection clears tenant context");
    }
    Check(await Rejected(tenantA, $"INSERT INTO public.students (\"TenantId\", \"Id\", \"StudentNumber\", \"FullName\") VALUES ('{tenantB}', gen_random_uuid(), '{marker}X', 'X')"), "cross-tenant INSERT rejected");
    Check(await Rejected(tenantA, $"UPDATE public.students SET \"TenantId\" = '{tenantB}' WHERE \"Id\" = '{aId}'"), "cross-tenant UPDATE rejected");
    var ownB = await InTenant(tenantB, async (c, tx) => await Scalar(c, tx, "SELECT count(*) FROM public.class_sections"));
    Check(ownB > 0, "B sees its own class sections (seeded demo data)");
    Check(await Rejected(tenantA, $"INSERT INTO public.risk_rules (tenant_id) VALUES ('{tenantB}')"), "cross-tenant risk rule INSERT rejected");
    Check(await Rejected(tenantA, $"UPDATE public.class_materials SET tenant_id = '{tenantB}'") || await InTenant(tenantA, async (c, tx) => await Scalar(c, tx, "SELECT count(*) FROM public.class_materials")) == 0,
        "class material cannot be moved to another tenant");
    Check(await InTenant(tenantA, async (c, tx) => await Scalar(c, tx, "SELECT count(*) FROM public.class_materials WHERE storage_path IS NOT NULL AND storage_path NOT LIKE tenant_id::text || '/%'")) == 0,
        "material file paths are prefixed with their tenant id");
    Check(await Rejected(tenantA, $"INSERT INTO public.class_sections (tenant_id, id, course_id, semester_id, code, name) SELECT '{tenantB}', gen_random_uuid(), \"Id\", gen_random_uuid(), 'x', 'x' FROM public.courses LIMIT 1"), "cross-tenant class section INSERT rejected");
    Check(await Rejected(tenantA, "DELETE FROM public.admin_audit_log"), "admin audit log is append-only (DELETE denied)");
    Check(await Rejected(tenantA, "UPDATE public.admin_audit_log SET action = 'x'"), "admin audit log is append-only (UPDATE denied)");
    Check(await Rejected(tenantA, $"INSERT INTO public.admin_audit_log (tenant_id, user_id, action, target) SELECT '{tenantB}', gen_random_uuid(), 'x', 'x'"), "cross-tenant admin audit INSERT rejected");
    // load_test_runs (015): own-tenant insert/update works, cross-tenant insert/move rejected, DELETE denied.
    var rlsRun = "rls-" + marker[..Math.Min(marker.Length, 20)];
    Check(await InTenant(tenantA, async (c, tx) => await Scalar(c, tx,
        $"INSERT INTO public.load_test_runs (tenant_id, run_id, status, count, seconds, snapshot, started_at) VALUES ('{tenantA}', '{rlsRun}', 'running', 1, 1, '{{}}', now()) RETURNING 1")) == 1,
        "load test run inserted under A context");
    Check(await Rejected(tenantA, $"INSERT INTO public.load_test_runs (tenant_id, run_id, status, count, seconds, snapshot, started_at) VALUES ('{tenantB}', '{rlsRun}', 'running', 1, 1, '{{}}', now())"), "cross-tenant load test run INSERT rejected");
    Check(await Rejected(tenantA, $"INSERT INTO public.load_test_runs (tenant_id, run_id, status, count, seconds, snapshot, started_at) VALUES ('{tenantA}', '{rlsRun}', 'running', 1, 1, '{{}}', now()); UPDATE public.load_test_runs SET tenant_id = '{tenantB}' WHERE run_id = '{rlsRun}'"),
        "load test run cannot be moved to another tenant");
    Check(await Rejected(tenantA, "DELETE FROM public.load_test_runs"), "load test runs cannot be deleted by the application role");
    await InTenant("not-a-uuid", async (c, tx) =>
    {
        try { await Scalar(c, tx, "SELECT count(*) FROM public.students"); throw new Exception("Invalid context unexpectedly succeeded"); }
        catch (PostgresException ex) when (ex.SqlState == "22P02") { passed.Add("invalid tenant context rejected"); }
        return true;
    });
    var concurrent = await Task.WhenAll(new[] { tenantA, tenantB }.Select(t => InTenant(t, async (c, tx) =>
        await Scalar(c, tx, $"SELECT count(*) FROM public.students WHERE \"StudentNumber\" = '{marker}{(t == tenantA ? "B" : "A")}'"))));
    Check(concurrent.All(count => count == 0), "concurrent A/B transactions isolated");
    var pooled = await Task.WhenAll(Enumerable.Range(0, 100).Select(i => InTenant(i % 2 == 0 ? tenantA : tenantB,
        async (c, tx) => await Scalar(c, tx,
            $"SELECT count(*) FROM public.students WHERE \"Id\" = '{(i % 2 == 0 ? aId : bId)}' AND \"TenantId\" = '{(i % 2 == 0 ? tenantA : tenantB)}'") == 1 &&
            await Scalar(c, tx, $"SELECT count(*) FROM public.students WHERE \"Id\" = '{(i % 2 == 0 ? bId : aId)}'") == 0)));
    Check(pooled.All(x => x), "100 interleaved A/B requests on two pooled connections remain isolated");
    Console.WriteLine($"PASS: {passed.Count} RLS assertions; physical backend PID {pidA} reused");
}
finally
{
    foreach (var (tenant, id) in new[] { (tenantA, aId), (tenantB, bId) })
        await InTenant(tenant, async (c, tx) =>
        {
            await using var delete = new NpgsqlCommand("DELETE FROM public.students WHERE \"Id\" = @id", c, tx);
            delete.Parameters.AddWithValue("id", id);
            await delete.ExecuteNonQueryAsync();
            return true;
        }, commit: true);
}

static class TenantTables
{
    // Every tenant-scoped table. New tables (012+) use snake_case tenant_id.
    public static readonly string[] SnakeCase = ["admin_audit_log", "class_sections", "enrollments", "class_grades",
        "class_materials", "assignments", "assignment_submissions", "attendance_sessions", "attendance_records", "risk_rules", "load_test_runs"];
    public static readonly string[] All = ["app_users", "students", "courses", "lecturers", "semesters",
        "exams", "questions", "exam_attempts", "exam_submissions", "submission_receipts", "submission_outbox",
        "grading_formulas", "grading_audit", "grade_results", "tenant_plugins", "plugin_deliveries", "plugin_audit",
        .. SnakeCase];
}
