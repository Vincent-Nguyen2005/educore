using Microsoft.Extensions.Configuration;
using Npgsql;

namespace EduCore.Infrastructure;

public sealed record TenantDefinition(Guid Id, string Slug);

public sealed class TenantCatalog
{
    private IReadOnlyDictionary<string, TenantDefinition> _tenants;
    private readonly string? _connectionString;

    public TenantCatalog(IConfiguration configuration)
    {
        _tenants = configuration.GetSection("Tenants").GetChildren()
            .Select(section => new TenantDefinition(
                Guid.TryParse(section["Id"], out var id) ? id : Guid.Empty,
                section.Key))
            .Where(tenant => tenant.Id != Guid.Empty)
            .ToDictionary(tenant => tenant.Slug, StringComparer.OrdinalIgnoreCase);
        var configured = configuration.GetConnectionString("EduCore");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            // Small dedicated pool for the catalog refresh; MinPoolSize must be reset or a large API minimum (e.g. 20)
            // makes the builder invalid and the refresh silently keeps a stale catalog (new tenants never resolve).
            var builder = new NpgsqlConnectionStringBuilder(configured) { MaxPoolSize = 5, MinPoolSize = 0 };
            _connectionString = builder.ConnectionString;
        }
    }

    public TenantDefinition? Find(string slug) => _tenants.GetValueOrDefault(slug);
    public TenantDefinition? Find(Guid id) => _tenants.Values.FirstOrDefault(x => x.Id == id);
    public IReadOnlyCollection<string> Slugs => _tenants.Keys.ToArray();

    public async Task RefreshAsync(CancellationToken ct)
    {
        if (_connectionString is null) return;
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SELECT \"Id\", \"Slug\" FROM public.tenant_registry WHERE \"State\" = 'Active'", connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var next = new Dictionary<string, TenantDefinition>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(ct))
        {
            var tenant = new TenantDefinition(reader.GetGuid(0), reader.GetString(1));
            next.Add(tenant.Slug, tenant);
        }
        _tenants = next;
    }
}
