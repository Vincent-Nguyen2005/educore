// Mock OpenID Connect identity provider for the demo: one realm (issuer) per school, each with its own RSA key and
// client id. Implicit flow (response_type=id_token): the browser is redirected back with an RS256-signed id_token.
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args.Contains("--health"))
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try { return (await client.GetAsync("http://127.0.0.1:8080/health")).IsSuccessStatusCode ? 0 : 1; } catch { return 1; }
}
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
var publicBase = (app.Configuration["Idp:PublicBase"] ?? "http://127.0.0.1:5175").TrimEnd('/');
var redirects = (app.Configuration["Idp:RedirectUris"] ?? "http://127.0.0.1:5174/").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
var realms = (app.Configuration["Idp:Realms"] ?? "a,b").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .ToDictionary(r => r, r => new Realm(r, $"educore-{r}", RSA.Create(2048), $"{r}-{Guid.NewGuid():N}"[..12],
        (app.Configuration[$"Idp:Users:{r}"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
string Issuer(Realm r) => $"{publicBase}/{r.Name}";
string Sign(Realm r, object payload)
{
    var header = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT", kid = r.Kid }));
    var body = B64(JsonSerializer.SerializeToUtf8Bytes(payload));
    var signature = r.Key.SignData(Encoding.ASCII.GetBytes($"{header}.{body}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    return $"{header}.{body}.{B64(signature)}";
}

app.MapGet("/health", () => Results.Ok(new { status = "ok", realms = realms.Keys }));
app.MapGet("/{realm}/.well-known/openid-configuration", IResult (string realm) => realms.TryGetValue(realm, out var r)
    ? Results.Ok(new { issuer = Issuer(r), authorization_endpoint = $"{Issuer(r)}/authorize", jwks_uri = $"{Issuer(r)}/jwks",
        response_types_supported = new[] { "id_token" }, id_token_signing_alg_values_supported = new[] { "RS256" } })
    : Results.NotFound());
app.MapGet("/{realm}/jwks", IResult (string realm) =>
{
    if (!realms.TryGetValue(realm, out var r)) return Results.NotFound();
    var p = r.Key.ExportParameters(false);
    return Results.Ok(new { keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = r.Kid, n = B64(p.Modulus!), e = B64(p.Exponent!) } } });
});
app.MapGet("/{realm}/authorize", IResult (string realm, string client_id, string redirect_uri, string? state, string? nonce, string? response_type) =>
{
    if (!realms.TryGetValue(realm, out var r) || client_id != r.ClientId) return Results.BadRequest("unknown realm/client");
    if (!redirects.Contains(redirect_uri)) return Results.BadRequest("redirect_uri not registered");
    static string e(string? s) => WebUtility.HtmlEncode(s ?? "");
    var users = string.Join("", r.Users.Select(u => $"<button name=\"email\" value=\"{e(u)}\">{e(u)}</button>"));
    var html = $"""
        <!doctype html><html lang="vi"><meta charset="utf-8"><title>IdP trường {e(realm.ToUpperInvariant())}</title>
        <body style="font-family:system-ui;max-width:520px;margin:40px auto">
        <h2>Cổng đăng nhập Trường {e(realm.ToUpperInvariant())} (IdP giả lập)</h2><p>Issuer: <code>{e(Issuer(r))}</code> · client: <code>{e(client_id)}</code></p>
        <form method="post" action="{e(Issuer(r))}/authorize">
          <input type="hidden" name="client_id" value="{e(client_id)}"><input type="hidden" name="redirect_uri" value="{e(redirect_uri)}">
          <input type="hidden" name="state" value="{e(state ?? "")}"><input type="hidden" name="nonce" value="{e(nonce ?? "")}">
          <p>Chọn tài khoản trường:</p><div style="display:grid;gap:8px">{users}</div>
          <p>hoặc nhập email: <input name="email_manual" type="email"> <button>Đăng nhập</button></p>
        </form></body></html>
        """;
    return Results.Content(html, "text/html; charset=utf-8");
});
app.MapPost("/{realm}/authorize", async Task<IResult> (string realm, HttpRequest request) =>
{
    var form = await request.ReadFormAsync();
    if (!realms.TryGetValue(realm, out var r) || form["client_id"] != r.ClientId) return Results.BadRequest("unknown realm/client");
    var redirect = form["redirect_uri"].ToString();
    if (!redirects.Contains(redirect)) return Results.BadRequest("redirect_uri not registered");
    var email = (string.IsNullOrWhiteSpace(form["email_manual"]) ? form["email"].ToString() : form["email_manual"].ToString()).Trim().ToLowerInvariant();
    if (email.Length is 0 or > 200) return Results.BadRequest("email required");
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var token = Sign(r, new { iss = Issuer(r), aud = r.ClientId, sub = B64(SHA256.HashData(Encoding.UTF8.GetBytes($"{realm}:{email}")))[..22],
        email, email_verified = true, nonce = form["nonce"].ToString(), iat = now, nbf = now, exp = now + 300 });
    return Results.Redirect($"{redirect}#id_token={Uri.EscapeDataString(token)}&state={Uri.EscapeDataString(form["state"].ToString())}");
});
app.Run();
return 0;

record Realm(string Name, string ClientId, RSA Key, string Kid, string[] Users);
