using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace EduCore.Api;

public static class AdminDashboardEndpoints
{
    public static void MapAdminDashboardEndpoints(this WebApplication app)
    {
        app.MapGet("/api/admin/dashboard", async (HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var now = DateTimeOffset.UtcNow;
            var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
            var snapshot = await session.RunAsync(async db => new
            {
                tenantId = tenant.TenantId,
                generatedAt = now,
                students = await db.Students.AsNoTracking().CountAsync(ct),
                courses = await db.Courses.AsNoTracking().CountAsync(ct),
                lecturers = await db.Lecturers.AsNoTracking().CountAsync(ct),
                classes = await db.ClassSections.AsNoTracking().CountAsync(ct),
                exams = await db.Exams.AsNoTracking().CountAsync(ct),
                activeExams = await db.Exams.AsNoTracking().CountAsync(x => x.OpensAt <= now && x.ClosesAt > now, ct),
                // Only attempts of exams that are open right now; unsubmitted attempts of closed exams are "missed", not "open".
                openAttempts = await db.ExamAttempts.AsNoTracking().CountAsync(x => x.Status == "Open" &&
                    db.Exams.Any(e => e.Id == x.ExamId && e.OpensAt <= now && e.ClosesAt > now), ct),
                submissionsToday = await db.ExamSubmissions.AsNoTracking().CountAsync(x => x.ReceivedAt >= today, ct),
                riskStudents = (await RiskService.EvaluateAsync(db, db.ClassSections, await RiskService.RuleAsync(db, ct), ct)).Select(x => x.StudentId).Distinct().Count(),
                receiptsPending = await db.SubmissionReceipts.AsNoTracking().CountAsync(x => x.Status == "Accepted", ct),
                receiptsProcessed = await db.SubmissionReceipts.AsNoTracking().CountAsync(x => x.Status == "Processed", ct),
                recentReceipts = await db.SubmissionReceipts.AsNoTracking()
                    .OrderByDescending(x => x.ReceivedAt).ThenByDescending(x => x.Id).Take(10)
                    .Select(x => new { x.Id, x.Status, x.ReceivedAt }).ToListAsync(ct)
            }, ct);
            return Results.Ok(snapshot);
        }).RequireAuthorization(policy => policy.RequireRole("TenantAdmin"));

        app.MapGet("/api/admin/load-demo", async (HttpContext http, TenantContext tenant, IConfiguration configuration, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var folder = configuration["LoadDemo:ResultsPath"];
            if (string.IsNullOrWhiteSpace(folder)) return Results.Ok(new { available = false });
            var path = Path.Combine(folder, $"qa01-progress-{tenant.Slug}.json");
            if (!File.Exists(path)) return Results.Ok(new { available = false });
            try
            {
                if (new FileInfo(path).Length > 65536) return Results.Problem("Invalid demo result size", statusCode: 503);
                await using var stream = File.OpenRead(path);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (document.RootElement.GetProperty("tenant").GetString() != tenant.Slug) return Results.Forbid();
                return Results.Ok(document.RootElement.Clone());
            }
            catch (IOException) { return Results.Problem("Demo result unavailable", statusCode: 503); }
            catch (JsonException) { return Results.Problem("Invalid demo result", statusCode: 503); }
        }).RequireAuthorization(policy => policy.RequireRole("TenantAdmin"));
    }
}
