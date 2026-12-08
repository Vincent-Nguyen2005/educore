using System.Collections.Concurrent;
using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace EduCore.Api;

/// <summary>
/// School SSO (OIDC implicit flow, id_token RS256). Each tenant has its own issuer and client id in configuration
/// (Sso:Tenants:{slug}:*). The tenant comes from the request host/header like every other call; the id_token must be
/// issued by THAT tenant's issuer for THAT tenant's client, so a token from school A's IdP is rejected by school B.
/// The user is then mapped by email to an active membership in the tenant (RLS-scoped lookup).
/// </summary>
public static class SsoEndpoints
{
    private static readonly ConcurrentDictionary<string, (DateTimeOffset At, JsonWebKeySet Keys)> Jwks = new();

    public static void MapSsoEndpoints(this WebApplication app)
    {
        app.MapGet("/api/auth/sso/config", (TenantContext tenant, IConfiguration config) =>
        {
            var section = config.GetSection($"Sso:Tenants:{tenant.Slug}");
            return section["Issuer"] is null ? Results.Ok(new { enabled = false })
                : Results.Ok(new { enabled = true, authorizeUrl = section["AuthorizeUrl"], clientId = section["ClientId"], issuer = section["Issuer"] });
        });
        app.MapPost("/api/auth/sso/callback", async (SsoCallback request, HttpContext http, TenantContext tenant, TenantDbSession session, TokenService tokens,
            IConfiguration config, IHttpClientFactory factory, ILoggerFactory logs, CancellationToken ct) =>
        {
            var section = config.GetSection($"Sso:Tenants:{tenant.Slug}");
            if (section["Issuer"] is not { } issuer || section["ClientId"] is not { } clientId || section["JwksUri"] is not { } jwksUri) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(request.IdToken) || request.IdToken.Length > 8192 || string.IsNullOrWhiteSpace(request.Nonce)) return Results.BadRequest();
            var result = await Validate(request.IdToken, issuer, clientId, jwksUri, factory, false, ct);
            if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException) result = await Validate(request.IdToken, issuer, clientId, jwksUri, factory, true, ct);
            if (!result.IsValid)
            {
                logs.CreateLogger("Sso").LogWarning("SSO token rejected for tenant {Tenant}: {Reason}", tenant.Slug, result.Exception?.GetType().Name);
                return Results.Unauthorized();
            }
            if ((result.Claims.TryGetValue("nonce", out var n) ? n as string : null) != request.Nonce) return Results.Unauthorized();
            var email = (result.Claims.TryGetValue("email", out var e) ? e as string : null)?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(email)) return Results.Unauthorized();
            var user = await session.RunAsync(db => db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Email == email && x.Active, ct), ct);
            if (user is null) return Results.Unauthorized();
            if (user.Role != "Student")
            {
                var entry = await session.RunAsync(async db =>
                {
                    var item = AdminAudit.Add(db, tenant.TenantId, user.Id, "auth.login", user.Email, new { role = user.Role, method = "sso", issuer });
                    await db.SaveChangesAsync(ct);
                    return item;
                }, ct);
                AdminAudit.Expose(http, entry);
            }
            return Results.Ok(new { access_token = tokens.Create(user), expires_in = 1800, role = user.Role, tenantId = tenant.TenantId, studentId = user.StudentId, email = user.Email });
        });
    }

    private static async Task<TokenValidationResult> Validate(string token, string issuer, string clientId, string jwksUri, IHttpClientFactory factory, bool refresh, CancellationToken ct)
    {
        if (refresh || !Jwks.TryGetValue(jwksUri, out var cached) || cached.At < DateTimeOffset.UtcNow.AddMinutes(-5))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            cached = (DateTimeOffset.UtcNow, new JsonWebKeySet(await factory.CreateClient("sso").GetStringAsync(jwksUri, timeout.Token)));
            Jwks[jwksUri] = cached;
        }
        return await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = issuer, ValidateIssuer = true, ValidAudience = clientId, ValidateAudience = true,
            IssuerSigningKeys = cached.Keys.GetSigningKeys(), ValidateIssuerSigningKey = true, ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(30), RequireSignedTokens = true
        });
    }
}

public sealed record SsoCallback(string IdToken, string Nonce);
