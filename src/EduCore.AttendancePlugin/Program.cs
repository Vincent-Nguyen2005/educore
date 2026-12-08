// QR attendance plugin. Runs as its own container and talks to the core only through the plugin HTTP interface:
//   GET  /manifest                    -> manifest (id, version, extension point, permissions)
//   POST /v1/sessions/token           -> signs a 60-second QR token for (tenant, session, class)
//   POST /v1/check-in/verify          -> verifies a scanned token for the tenant the core resolved server-side
// Tokens are HMAC-SHA256 signed with a per-tenant key derived from the plugin master key, so a QR code issued for
// tenant A never verifies under tenant B. The plugin keeps no state; the core stores sessions and records under RLS.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args.Contains("--health"))
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try { return (await client.GetAsync("http://127.0.0.1:8080/manifest")).IsSuccessStatusCode ? 0 : 1; } catch { return 1; }
}
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
var masterKey = app.Configuration["Plugin:MasterKey"] is { Length: >= 32 } k ? Encoding.UTF8.GetBytes(k) : throw new InvalidOperationException("Plugin:MasterKey (>= 32 chars) is required");
var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "manifest.json"))).RootElement.Clone();
var ttl = TimeSpan.FromSeconds(app.Configuration.GetValue("Plugin:TokenSeconds", 60));

byte[] TenantKey(Guid tenantId) => HMACSHA256.HashData(masterKey, Encoding.UTF8.GetBytes($"qr:{tenantId}"));
bool CoreAuthorized(HttpRequest request) =>
    CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(request.Headers["X-Plugin-Key"].ToString()), Encoding.UTF8.GetBytes(app.Configuration["Plugin:MasterKey"]!));
static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
static byte[] FromB64(string s) { s = s.Replace('-', '+').Replace('_', '/'); return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=')); }

app.MapGet("/manifest", () => Results.Json(manifest));
app.MapPost("/v1/sessions/token", (TokenRequest request, HttpRequest http) =>
{
    if (!CoreAuthorized(http)) return Results.Unauthorized();
    var expires = DateTimeOffset.UtcNow.Add(ttl);
    var payload = Encoding.UTF8.GetBytes($"{request.TenantId}|{request.SessionId}|{request.ClassId}|{expires.ToUnixTimeSeconds()}");
    var token = $"{B64(payload)}.{B64(HMACSHA256.HashData(TenantKey(request.TenantId), payload))}";
    return Results.Ok(new { token, expiresAt = expires, qr = $"educore-attendance:{token}" });
});
app.MapPost("/v1/check-in/verify", (VerifyRequest request, HttpRequest http) =>
{
    if (!CoreAuthorized(http)) return Results.Unauthorized();
    try
    {
        var raw = request.Token.StartsWith("educore-attendance:", StringComparison.Ordinal) ? request.Token["educore-attendance:".Length..] : request.Token;
        var parts = raw.Split('.');
        if (parts.Length != 2) return Results.Ok(new { valid = false, reason = "malformed" });
        var payload = FromB64(parts[0]);
        if (!CryptographicOperations.FixedTimeEquals(FromB64(parts[1]), HMACSHA256.HashData(TenantKey(request.TenantId), payload)))
            return Results.Ok(new { valid = false, reason = "signature" });
        var fields = Encoding.UTF8.GetString(payload).Split('|');
        if (fields.Length != 4 || Guid.Parse(fields[0]) != request.TenantId) return Results.Ok(new { valid = false, reason = "tenant" });
        if (DateTimeOffset.FromUnixTimeSeconds(long.Parse(fields[3])) < DateTimeOffset.UtcNow) return Results.Ok(new { valid = false, reason = "expired" });
        return Results.Ok(new { valid = true, sessionId = Guid.Parse(fields[1]), classId = Guid.Parse(fields[2]) });
    }
    catch (FormatException) { return Results.Ok(new { valid = false, reason = "malformed" }); }
});
app.Run();
return 0;

record TokenRequest(Guid TenantId, Guid SessionId, Guid ClassId);
record VerifyRequest(Guid TenantId, string Token);
