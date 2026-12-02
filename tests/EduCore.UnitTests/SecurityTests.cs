using EduCore.Api;
using EduCore.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace EduCore.UnitTests;

public sealed class SecurityTests
{
    [Fact]
    public void PasswordHashVerifiesCorrectPasswordOnly()
    {
        var encoded = PasswordService.Hash("very-long-demo-password");
        Assert.True(PasswordService.Verify("very-long-demo-password", encoded));
        Assert.False(PasswordService.Verify("wrong-long-demo-password", encoded));
        Assert.False(PasswordService.Verify("very-long-demo-password", "invalid"));
    }

    [Fact]
    public void ShortPasswordCannotBeCreated()
    {
        Assert.Throws<ArgumentException>(() => PasswordService.Hash("short"));
    }

    [Fact]
    public void TenantCatalogRejectsUnknownOrInvalidTenant()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Tenants:a:Id"] = "11111111-1111-4111-8111-111111111111",
            ["Tenants:invalid:Id"] = "not-a-guid"
        }).Build();
        var catalog = new TenantCatalog(config);
        Assert.NotNull(catalog.Find("a"));
        Assert.Null(catalog.Find("b"));
        Assert.Null(catalog.Find("invalid"));
    }

    [Fact]
    public void TenantContextCannotBeReassigned()
    {
        var context = new TenantContext();
        context.Set(new TenantDefinition(Guid.NewGuid(), "a"));
        Assert.Throws<InvalidOperationException>(() => context.Set(new TenantDefinition(Guid.NewGuid(), "b")));
    }
}
