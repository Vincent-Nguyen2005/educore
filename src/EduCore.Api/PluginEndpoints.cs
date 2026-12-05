using System.Security.Claims;
using EduCore.Domain;
using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EduCore.Api;

public static class PluginEndpoints
{
    public static void MapPluginEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/plugins").RequireAuthorization(p => p.RequireRole("TenantAdmin"));
        group.MapGet("/catalog", async (TenantDbSession session, CancellationToken ct) =>
            Results.Ok(await session.RunAsync(db => db.PluginCatalog.AsNoTracking()
                .Where(x => x.Approved && x.MinCoreVersion <= 1).OrderBy(x => x.Id).ToListAsync(ct), ct)));
        group.MapGet("/", async (TenantDbSession session, CancellationToken ct) =>
            Results.Ok(await session.RunAsync(db => db.TenantPlugins.AsNoTracking().OrderBy(x => x.PluginId).ToListAsync(ct), ct)));
        group.MapGet("/deliveries", async (TenantDbSession session, CancellationToken ct) =>
            Results.Ok(await session.RunAsync(db => db.PluginDeliveries.AsNoTracking().OrderByDescending(x => x.NextAttemptAt).Take(100).ToListAsync(ct), ct)));
        group.MapPost("/{id}/install", async (string id, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
            await Change(id, "Install", http, tenant, session, ct));
        group.MapPost("/{id}/enable", async (string id, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
            await Change(id, "Enable", http, tenant, session, ct));
        group.MapPost("/{id}/disable", async (string id, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
            await Change(id, "Disable", http, tenant, session, ct));
        group.MapDelete("/{id}", async (string id, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
            await Change(id, "Uninstall", http, tenant, session, ct));
    }

    private static async Task<IResult> Change(string id, string action, HttpContext http,
        TenantContext tenant, TenantDbSession session, CancellationToken ct)
    {
        if (id.Length is < 1 or > 64 || !Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.User.FindFirstValue("sub"), out var actor))
            return Results.BadRequest();
        var outcome = await session.RunAsync(async db =>
        {
            var catalog = await db.PluginCatalog.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (catalog is null || ((action is "Install" or "Enable") && (!catalog.Approved || catalog.MinCoreVersion > 1)))
                return (Code: 404, State: "");
            var installed = await db.TenantPlugins.SingleOrDefaultAsync(x => x.PluginId == id, ct);
            if (action == "Install")
            {
                if (installed is null)
                {
                    installed = new TenantPlugin { TenantId = tenant.TenantId, PluginId = id };
                    db.TenantPlugins.Add(installed);
                }
                else if (installed.State == "Uninstalled") installed.State = "Installed";
                else return (Code: 409, State: installed.State);
            }
            else
            {
                if (installed is null || installed.State == "Uninstalled") return (Code: 404, State: "");
                if (action == "Enable" && installed.State is "Installed" or "Disabled") installed.State = "Enabled";
                else if (action == "Disable" && installed.State == "Enabled") installed.State = "Disabled";
                else if (action == "Uninstall") installed.State = "Uninstalled";
                else return (Code: 409, State: installed.State);
            }
            db.PluginAudit.Add(new PluginAudit { TenantId = tenant.TenantId, Id = Guid.NewGuid(),
                PluginId = id, Action = action, ActorId = actor });
            var entry = AdminAudit.Add(db, tenant.TenantId, actor, $"plugin.{action.ToLowerInvariant()}", $"plugin:{id}",
                new { pluginId = id, catalog.Version, state = installed.State });
            await db.SaveChangesAsync(ct);
            AdminAudit.Expose(http, entry);
            return (Code: 200, State: installed.State);
        }, ct);
        return outcome.Code switch
        {
            200 => Results.Ok(new { pluginId = id, state = outcome.State }),
            404 => Results.NotFound(),
            _ => Results.Conflict(new { pluginId = id, state = outcome.State })
        };
    }
}
