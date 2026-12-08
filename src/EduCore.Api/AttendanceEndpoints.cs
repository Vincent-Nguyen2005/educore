using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using EduCore.Domain;
using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EduCore.Api;

/// <summary>Plugin manifest contract. Validated before an operator registers a plugin (no core redeploy needed).</summary>
public sealed record PluginManifest(string Id, string Version, string? Name, string ExtensionPoint, string[] Permissions, string Endpoint, int MinCoreVersion = 1)
{
    public static readonly string[] ExtensionPoints = ["submission.accepted", "grading.formula", "dashboard.widget", "attendance.session"];
    public static readonly string[] AllowedPermissions = ["receipt.read", "attendance.write", "class.read"];
    public const int CoreVersion = 1;

    public static PluginManifest? Parse(string json, out string? error)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize<PluginManifest>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (manifest is null) { error = "Manifest rỗng"; return null; }
            error = manifest.Validate(Environment.GetEnvironmentVariable("EDUCORE_PLUGIN_ALLOWED_HOSTS")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                ?? ["attendance-plugin", "net-notification-plugin"]);
            return error is null ? manifest : null;
        }
        catch (JsonException ex) { error = $"JSON không hợp lệ: {ex.Message}"; return null; }
    }

    public string? Validate(IReadOnlyCollection<string> allowedHosts)
    {
        if (string.IsNullOrWhiteSpace(Id) || !Regex.IsMatch(Id, "^[a-z][a-z0-9-]{2,40}$")) return "id phải dạng a-z0-9- (3–41 ký tự)";
        if (string.IsNullOrWhiteSpace(Version) || !Regex.IsMatch(Version, @"^\d{1,3}\.\d{1,3}\.\d{1,3}$")) return "version phải dạng semver MAJOR.MINOR.PATCH";
        if (!ExtensionPoints.Contains(ExtensionPoint)) return $"extension point không hỗ trợ: {ExtensionPoint}";
        if (Permissions is not { Length: > 0 }) return "phải khai báo ít nhất một quyền";
        if (Permissions.FirstOrDefault(p => !AllowedPermissions.Contains(p)) is { } bad) return $"quyền không được phép: {bad}";
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return "endpoint phải là URL http(s)";
        if (!allowedHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)) return $"endpoint host '{uri.Host}' không nằm trong danh sách cho phép";
        if (MinCoreVersion > CoreVersion) return $"plugin yêu cầu core v{MinCoreVersion}, core hiện tại v{CoreVersion}";
        return null;
    }
}

public static class AttendanceEndpoints
{
    public const string PluginId = "attendance-qr";

    // The plugin's base URL comes from the runtime registry (plugin_catalog), never from a deploy-time setting.
    private static Task<string?> EnabledPluginUrl(EduCoreDbContext db, CancellationToken ct) =>
        db.TenantPlugins.Where(p => p.PluginId == PluginId && p.State == "Enabled")
            .Join(db.PluginCatalog.Where(c => c.Approved && c.ExtensionPoint == "attendance.session"), p => p.PluginId, c => c.Id, (p, c) => c.BaseUrl)
            .SingleOrDefaultAsync(ct);

    private static async Task<(int Status, JsonElement Body)> CallPlugin(IHttpClientFactory factory, IConfiguration config, string baseUrl, string path, object body, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(config.GetValue("Plugins:TimeoutMs", 3000)));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(baseUrl), path)) { Content = JsonContent.Create(body) };
            request.Headers.Add("X-Plugin-Key", config["Plugins:AttendanceKey"]);
            using var response = await factory.CreateClient("plugins").SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode) return (502, default);
            return (200, await response.Content.ReadFromJsonAsync<JsonElement>(timeout.Token));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (504, default); }
        catch (HttpRequestException) { return (502, default); }
    }

    private static IResult PluginFailure(int status) => Results.Json(new { error = status == 504 ? "Plugin điểm danh không phản hồi (timeout)" : "Plugin điểm danh lỗi" }, statusCode: status);
    private static IResult NotEnabled() => Results.Json(new { error = "Plugin điểm danh chưa được bật cho trường này" }, statusCode: 409);

    public static void MapAttendanceEndpoints(this WebApplication app)
    {
        app.MapPost("/api/attendance/sessions", async (OpenSession request, HttpContext http, TenantContext tenant, TenantDbSession session, IHttpClientFactory factory, IConfiguration config, CancellationToken ct) =>
        {
            if (AdminAudit.UserId(http.User) is not Guid actor) return Results.BadRequest();
            var check = await session.RunAsync(async db => (Url: await EnabledPluginUrl(db, ct), Allowed: await ClassAccess.CanManage(db, http, request.ClassId, ct)), ct);
            if (check.Url is null) return NotEnabled();
            if (!check.Allowed) return Results.NotFound();
            var sessionId = Guid.NewGuid();
            var (status, body) = await CallPlugin(factory, config, check.Url, "/v1/sessions/token", new { tenantId = tenant.TenantId, sessionId, classId = request.ClassId }, ct);
            if (status != 200) return PluginFailure(status);
            var expiresAt = body.GetProperty("expiresAt").GetDateTimeOffset();
            await session.RunAsync(async db =>
            {
                db.AttendanceSessions.Add(new AttendanceSession { TenantId = tenant.TenantId, Id = sessionId, ClassId = request.ClassId, OpenedBy = actor, ExpiresAt = expiresAt });
                AdminAudit.Add(db, tenant.TenantId, actor, "attendance.session.open", $"class:{request.ClassId}", new { sessionId, expiresAt, summary = $"Mở phiên điểm danh QR 60 giây" });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return true;
            }, ct);
            return Results.Ok(new { sessionId, classId = request.ClassId, token = body.GetProperty("token").GetString(), qr = body.GetProperty("qr").GetString(), expiresAt });
        }).RequireAuthorization(p => p.RequireRole("TenantAdmin", "Lecturer"));

        app.MapGet("/api/attendance/sessions/{id:guid}", async (Guid id, HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            var result = await session.RunAsync(async db =>
            {
                var s = await db.AttendanceSessions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
                if (s is null || !await ClassAccess.Visible(db, http).AnyAsync(c => c.Id == s.ClassId, ct)) return null;
                return new { s.Id, s.ClassId, s.OpenedAt, s.ExpiresAt, present = await db.AttendanceRecords.CountAsync(r => r.SessionId == id, ct),
                    enrolled = await db.Enrollments.CountAsync(e => e.ClassId == s.ClassId, ct) };
            }, ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).RequireAuthorization(p => p.RequireRole("TenantAdmin", "Lecturer", "Registrar"));

        // The student scans the QR; the core asks the plugin to verify it for the tenant resolved from the JWT, then stores the record under RLS.
        app.MapPost("/api/attendance/check-in", async (CheckIn request, HttpContext http, TenantContext tenant, TenantDbSession session, IHttpClientFactory factory, IConfiguration config, CancellationToken ct) =>
        {
            var studentId = ClassAccess.StudentId(http);
            if (studentId is null || string.IsNullOrWhiteSpace(request.Token) || request.Token.Length > 600) return Results.BadRequest();
            var url = await session.RunAsync(db => EnabledPluginUrl(db, ct), ct);
            if (url is null) return NotEnabled();
            var (status, body) = await CallPlugin(factory, config, url, "/v1/check-in/verify", new { tenantId = tenant.TenantId, token = request.Token.Trim() }, ct);
            if (status != 200) return PluginFailure(status);
            if (!body.GetProperty("valid").GetBoolean()) return Results.BadRequest(new { error = $"Mã QR không hợp lệ ({body.GetProperty("reason").GetString()})" });
            var sessionId = body.GetProperty("sessionId").GetGuid();
            var outcome = await session.RunAsync(async db =>
            {
                var s = await db.AttendanceSessions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sessionId, ct);
                if (s is null) return (Code: 404, Class: "");
                if (s.ExpiresAt < DateTimeOffset.UtcNow) return (Code: 410, Class: "");
                if (!await ClassAccess.IsEnrolled(db, studentId.Value, s.ClassId, ct)) return (Code: 403, Class: "");
                if (!await db.AttendanceRecords.AnyAsync(r => r.SessionId == sessionId && r.StudentId == studentId, ct))
                {
                    db.AttendanceRecords.Add(new AttendanceRecord { TenantId = tenant.TenantId, SessionId = sessionId, StudentId = studentId.Value });
                    await db.SaveChangesAsync(ct);
                }
                return (Code: 200, Class: await db.ClassSections.Where(c => c.Id == s.ClassId).Select(c => c.Code).SingleAsync(ct));
            }, ct);
            return outcome.Code switch
            {
                200 => Results.Ok(new { sessionId, classCode = outcome.Class, checkedIn = true }),
                410 => Results.Json(new { error = "Phiên điểm danh đã hết hạn" }, statusCode: 410),
                403 => Results.Json(new { error = "Bạn không thuộc lớp này" }, statusCode: 403),
                _ => Results.NotFound()
            };
        }).RequireAuthorization(p => p.RequireRole("Student"));

        app.MapGet("/api/my/attendance", async (HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            var studentId = ClassAccess.StudentId(http);
            if (studentId is null) return Results.Forbid();
            return Results.Ok(await session.RunAsync(db =>
                (from s in db.AttendanceSessions join e in db.Enrollments on s.ClassId equals e.ClassId join c in db.ClassSections on s.ClassId equals c.Id
                 where e.StudentId == studentId orderby s.OpenedAt descending
                 select new { s.Id, classCode = c.Code, s.OpenedAt, present = db.AttendanceRecords.Any(r => r.SessionId == s.Id && r.StudentId == studentId) })
                .Take(50).ToListAsync(ct), ct));
        }).RequireAuthorization(p => p.RequireRole("Student"));
    }
}

public sealed record OpenSession(Guid ClassId);
public sealed record CheckIn(string Token);
