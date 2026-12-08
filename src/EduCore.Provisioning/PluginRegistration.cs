using EduCore.Api;
using Npgsql;

/// <summary>
/// Operator command: validates a plugin manifest and registers (approves) it in the control-plane catalog. The core
/// reads the catalog at runtime, so a newly registered plugin can be installed/enabled per tenant without a redeploy.
/// The catalog is written with the bootstrap role (the application role can only read it).
/// </summary>
public static class PluginRegistration
{
    public static async Task RunAsync(string manifestPath)
    {
        var manifest = PluginManifest.Parse(await File.ReadAllTextAsync(manifestPath), out var error);
        if (manifest is null)
        {
            Console.Error.WriteLine($"REJECTED manifest={Path.GetFileName(manifestPath)} reason={error}");
            Environment.Exit(2);
        }
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = 5434, Database = "educore_net", Username = "postgres",
            Password = Environment.GetEnvironmentVariable("EDUCORE_PROVISION_DB_PASSWORD") ?? throw new InvalidOperationException("EDUCORE_PROVISION_DB_PASSWORD is required")
        };
        await using var db = new NpgsqlConnection(builder.ConnectionString);
        await db.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO public.plugin_catalog ("Id","Version","ExtensionPoint","EndpointKey","Permission","MinCoreVersion","Approved","BaseUrl","Permissions","RegisteredAt")
            VALUES (@id,@version,@point,@id,@permission,@min,true,@url,@permissions,now())
            ON CONFLICT ("Id") DO UPDATE SET "Version" = EXCLUDED."Version", "ExtensionPoint" = EXCLUDED."ExtensionPoint", "Permission" = EXCLUDED."Permission",
              "MinCoreVersion" = EXCLUDED."MinCoreVersion", "Approved" = true, "BaseUrl" = EXCLUDED."BaseUrl", "Permissions" = EXCLUDED."Permissions", "RegisteredAt" = now()
            """, db);
        cmd.Parameters.AddWithValue("id", manifest.Id);
        cmd.Parameters.AddWithValue("version", manifest.Version);
        cmd.Parameters.AddWithValue("point", manifest.ExtensionPoint);
        cmd.Parameters.AddWithValue("permission", manifest.Permissions[0]);
        cmd.Parameters.AddWithValue("min", manifest.MinCoreVersion);
        cmd.Parameters.AddWithValue("url", manifest.Endpoint);
        cmd.Parameters.AddWithValue("permissions", string.Join(',', manifest.Permissions));
        await cmd.ExecuteNonQueryAsync();
        Console.WriteLine($"REGISTERED plugin={manifest.Id} version={manifest.Version} point={manifest.ExtensionPoint} permissions={string.Join(',', manifest.Permissions)} endpoint={manifest.Endpoint}");
    }
}
