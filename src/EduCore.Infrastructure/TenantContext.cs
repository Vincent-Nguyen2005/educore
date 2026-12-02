namespace EduCore.Infrastructure;

public sealed class TenantContext
{
    public Guid TenantId { get; private set; }
    public string Slug { get; private set; } = "";

    public void Set(TenantDefinition tenant)
    {
        if (TenantId != Guid.Empty) throw new InvalidOperationException("Tenant context already set");
        TenantId = tenant.Id;
        Slug = tenant.Slug;
    }
}
