using Microsoft.Extensions.Configuration;

namespace EduCore.Infrastructure;

public sealed record TenantDefinition(Guid Id, string Slug);

public sealed class TenantCatalog
{
    private readonly Dictionary<string, TenantDefinition> _tenants;

    public TenantCatalog(IConfiguration configuration)
    {
        _tenants = configuration.GetSection("Tenants").GetChildren()
            .Select(section => new TenantDefinition(
                Guid.TryParse(section["Id"], out var id) ? id : Guid.Empty,
                section.Key))
            .Where(tenant => tenant.Id != Guid.Empty)
            .ToDictionary(tenant => tenant.Slug, StringComparer.OrdinalIgnoreCase);
    }

    public TenantDefinition? Find(string slug) => _tenants.GetValueOrDefault(slug);
    public IReadOnlyCollection<string> Slugs => _tenants.Keys;
}
