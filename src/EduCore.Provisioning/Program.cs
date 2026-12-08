using System.Text.RegularExpressions;
using EduCore.Api;
using Npgsql;

if (args.Length >= 1 && args[0] == "--reset-demo")
{
    await DemoSeeder.RunAsync(args.Skip(1).ToArray());
    return;
}
if (args.Length == 2 && args[0] == "--register-plugin")
{
    await PluginRegistration.RunAsync(args[1]);
    return;
}
if (args.Length != 2 || !Regex.IsMatch(args[0], "^[a-z][a-z0-9-]{0,30}$") ||
    !Regex.IsMatch(args[1], "^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$"))
    throw new ArgumentException("Usage: EduCore.Provisioning <slug> <admin-email>");
var slug = args[0];
var email = args[1].ToLowerInvariant();
var dbPassword = Environment.GetEnvironmentVariable("EDUCORE_PROVISION_DB_PASSWORD")
    ?? throw new InvalidOperationException("EDUCORE_PROVISION_DB_PASSWORD is required");
var adminPassword = Environment.GetEnvironmentVariable("EDUCORE_PROVISION_ADMIN_PASSWORD")
    ?? throw new InvalidOperationException("EDUCORE_PROVISION_ADMIN_PASSWORD is required");
if (adminPassword.Length < 12) throw new ArgumentException("Admin password must be at least 12 characters");
var builder = new NpgsqlConnectionStringBuilder
{
    Host = "127.0.0.1", Port = 5434, Database = "educore_net", Username = "postgres", Password = dbPassword
};
await using var db = new NpgsqlConnection(builder.ConnectionString);
await db.OpenAsync();

async Task<object?> Scalar(string sql, params (string Name, object Value)[] values)
{
    await using var cmd = new NpgsqlCommand(sql, db);
    foreach (var (name, value) in values) cmd.Parameters.AddWithValue(name, value);
    return await cmd.ExecuteScalarAsync();
}
async Task Exec(string sql, params (string Name, object Value)[] values)
{
    await using var cmd = new NpgsqlCommand(sql, db);
    foreach (var (name, value) in values) cmd.Parameters.AddWithValue(name, value);
    await cmd.ExecuteNonQueryAsync();
}

var existing = await Scalar("SELECT \"Id\" FROM public.tenant_registry WHERE \"Slug\"=@slug", ("slug", slug));
var tenantId = existing is Guid id ? id : Guid.NewGuid();
if (existing is null)
{
    await Exec("INSERT INTO public.tenant_registry (\"Id\",\"Slug\",\"State\") VALUES (@id,@slug,'Pending')",
        ("id", tenantId), ("slug", slug));
    await Exec("INSERT INTO public.tenant_provision_audit (\"Id\",\"TenantId\",\"Action\") VALUES (gen_random_uuid(),@id,'Requested')", ("id", tenantId));
}
var state = (string?)await Scalar("SELECT \"State\" FROM public.tenant_registry WHERE \"Id\"=@id", ("id", tenantId));
if (state == "Active")
{
    Console.WriteLine($"ALREADY_ACTIVE slug={slug} id={tenantId}");
    return;
}
if (state != "Pending") throw new InvalidOperationException("Tenant is not provisionable");

try
{
    var userExists = await Scalar("SELECT \"Id\" FROM public.app_users WHERE \"TenantId\"=@id AND \"Email\"=@email",
        ("id", tenantId), ("email", email));
    if (userExists is null)
    {
        await Exec("INSERT INTO public.app_users (\"TenantId\",\"Id\",\"Email\",\"PasswordHash\",\"Role\",\"Active\") VALUES (@id,gen_random_uuid(),@email,@hash,'TenantAdmin',true)",
            ("id", tenantId), ("email", email), ("hash", PasswordService.Hash(adminPassword)));
    }
    var adminOk = (long)(await Scalar("SELECT count(*) FROM public.app_users WHERE \"TenantId\"=@id AND \"Email\"=@email AND \"Role\"='TenantAdmin' AND \"Active\"",
        ("id", tenantId), ("email", email)) ?? 0L);
    if (adminOk != 1) throw new InvalidOperationException("Admin account validation failed");
    await Exec("INSERT INTO public.grading_formulas (\"TenantId\",\"Version\",\"AttendanceWeight\",\"MidtermWeight\",\"FinalWeight\",\"Published\") VALUES (@id,1,20,30,50,true) ON CONFLICT (\"TenantId\",\"Version\") DO NOTHING", ("id", tenantId));
    await using (var tx = await db.BeginTransactionAsync())
    {
        await using var role = new NpgsqlCommand("SET LOCAL ROLE educore_app", db, tx);
        await role.ExecuteNonQueryAsync();
        await using var context = new NpgsqlCommand("SELECT set_config('app.tenant_id', @id, true)", db, tx);
        context.Parameters.AddWithValue("id", tenantId.ToString());
        await context.ExecuteNonQueryAsync();
        await using var own = new NpgsqlCommand("SELECT count(*) FROM public.app_users", db, tx);
        if (Convert.ToInt64(await own.ExecuteScalarAsync()) != 1) throw new InvalidOperationException("Tenant isolation smoke test failed");
        await using var cross = new NpgsqlCommand("SELECT count(*) FROM public.app_users WHERE \"TenantId\" <> @id", db, tx);
        cross.Parameters.AddWithValue("id", tenantId);
        if (Convert.ToInt64(await cross.ExecuteScalarAsync()) != 0) throw new InvalidOperationException("Cross-tenant data visible");
        await tx.RollbackAsync();
    }
    await Exec("UPDATE public.tenant_registry SET \"State\"='Active',\"ActivatedAt\"=now() WHERE \"Id\"=@id AND \"State\"='Pending'", ("id", tenantId));
    await Exec("INSERT INTO public.tenant_provision_audit (\"Id\",\"TenantId\",\"Action\") VALUES (gen_random_uuid(),@id,'Activated')", ("id", tenantId));
    Console.WriteLine($"ACTIVE slug={slug} id={tenantId} admin={email}");
}
catch
{
    await Exec("INSERT INTO public.tenant_provision_audit (\"Id\",\"TenantId\",\"Action\") VALUES (gen_random_uuid(),@id,'Failed')", ("id", tenantId));
    Console.Error.WriteLine($"FAILED slug={slug}; tenant remains Pending and can be retried");
    throw;
}
