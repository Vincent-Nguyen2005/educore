using EduCore.Infrastructure;
using System.Net;

namespace EduCore.Api;

public sealed class TenantResolutionMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http, TenantCatalog catalog, TenantContext context)
    {
        if (!http.Request.Path.StartsWithSegments("/api") || http.Request.Path == "/api/version")
        {
            await next(http);
            return;
        }

        var host = http.Request.Host.Host;
        var hostSlug = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || IPAddress.TryParse(host, out _)
            ? ""
            : host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
                ? host[..^".localhost".Length]
                : host.Contains('.') ? host.Split('.')[0] : "";
        var headerSlug = http.Request.Headers["X-Tenant-Slug"].ToString();
        if (hostSlug.Length > 0 && headerSlug.Length > 0 && !string.Equals(hostSlug, headerSlug, StringComparison.OrdinalIgnoreCase))
        {
            http.Response.StatusCode = 403;
            return;
        }
        var slug = hostSlug.Length > 0 ? hostSlug : headerSlug;
        var tenant = catalog.Find(slug);
        if (tenant is null)
        {
            http.Response.StatusCode = 404;
            return;
        }
        context.Set(tenant);

        if (http.User.Identity?.IsAuthenticated == true &&
            http.User.FindFirst("tenant_id")?.Value != tenant.Id.ToString())
        {
            http.Response.StatusCode = 403;
            return;
        }
        await next(http);
    }
}
