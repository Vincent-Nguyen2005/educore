using System.Security.Claims;
using System.Text.Json;
using EduCore.Domain;
using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EduCore.Api;

public static class AdminAudit
{
    public const string HeaderName = "X-Audit-Id";

    public static Guid? UserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub"), out var id) ? id : null;

    // Adds an audit row to the caller's unit of work so the change and its audit commit atomically.
    public static AdminAuditLog Add(EduCoreDbContext db, Guid tenantId, Guid userId, string action, string target, object? payload = null)
    {
        var entry = new AdminAuditLog
        {
            TenantId = tenantId, UserId = userId, Action = action,
            Target = target.Length > 200 ? target[..200] : target,
            PayloadJson = JsonSerializer.Serialize(payload ?? new { })
        };
        db.AdminAuditLog.Add(entry);
        return entry;
    }

    public static void Expose(HttpContext http, AdminAuditLog? entry)
    {
        if (entry is { Id: > 0 }) http.Response.Headers[HeaderName] = entry.Id.ToString();
    }
}

public static class AdminAuditEndpoints
{
    public static void MapAdminAuditEndpoints(this WebApplication app)
    {
        // Identity comes from the validated JWT; the tenant comes from TenantContext, which the middleware only
        // accepts when it equals the token's tenant_id claim. The user row is re-read under RLS (membership check).
        app.MapGet("/api/me", async (HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var userId = AdminAudit.UserId(http.User);
            if (userId is null) return Results.Unauthorized();
            var me = await session.RunAsync(async db =>
            {
                var user = await db.Users.AsNoTracking().Where(x => x.Id == userId && x.Active)
                    .Select(x => new { x.Id, x.Email, x.Role }).SingleOrDefaultAsync(ct);
                if (user is null) return null;
                var tenantName = await db.Database.SqlQuery<string?>(
                    $"SELECT \"DisplayName\" AS \"Value\" FROM public.tenant_registry WHERE \"Id\" = {tenant.TenantId} AND \"State\" = 'Active'")
                    .SingleOrDefaultAsync(ct);
                return new { user, tenantName };
            }, ct);
            if (me is null) return Results.Unauthorized();
            var expClaim = http.User.FindFirstValue("exp");
            DateTimeOffset? expiresAt = long.TryParse(expClaim, out var exp) ? DateTimeOffset.FromUnixTimeSeconds(exp) : null;
            return Results.Ok(new
            {
                userId = me.user.Id,
                displayName = me.user.Email.Split('@')[0],
                email = me.user.Email,
                role = me.user.Role,
                tenantId = tenant.TenantId,
                tenantCode = tenant.Slug,
                tenantName = me.tenantName ?? $"Trường {tenant.Slug.ToUpperInvariant()}",
                tokenExpiresAt = expiresAt
            });
        }).RequireAuthorization();

        app.MapGet("/api/admin/audit", async (int? take, HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var limit = Math.Clamp(take ?? 50, 1, 200);
            var rows = await session.RunAsync(db =>
                (from log in db.AdminAuditLog.AsNoTracking()
                 join user in db.Users.AsNoTracking() on new { log.TenantId, Id = log.UserId } equals new { user.TenantId, user.Id } into users
                 from user in users.DefaultIfEmpty()
                 orderby log.Id descending
                 select new { log.Id, log.TenantId, log.UserId, actorEmail = user == null ? null : user.Email,
                     log.Action, log.Target, payload = log.PayloadJson, log.CreatedAt })
                .Take(limit).ToListAsync(ct), ct);
            return Results.Ok(rows);
        }).RequireAuthorization(policy => policy.RequireRole("TenantAdmin"));
    }
}
