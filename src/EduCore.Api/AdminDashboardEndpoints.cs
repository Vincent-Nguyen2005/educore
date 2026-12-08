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

        app.MapGet("/api/admin/load-demo", async (HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            // Latest run of this tenant from PostgreSQL (FORCE RLS), shared by every API replica. The load generator
            // writes progress and the final ADR-009 verdict there; nothing is kept in one replica's memory or disk.
            http.Response.Headers.CacheControl = "no-store";
            var snapshot = await session.RunAsync(db => db.Database
                .SqlQueryRaw<string>("SELECT snapshot::text AS \"Value\" FROM public.load_test_runs ORDER BY updated_at DESC LIMIT 1")
                .FirstOrDefaultAsync(ct), ct);
            if (snapshot is null) return Results.Ok(new { available = false });
            using var document = JsonDocument.Parse(snapshot);
            return Results.Ok(document.RootElement.Clone());
        }).RequireAuthorization(policy => policy.RequireRole("TenantAdmin"));
    }
}
