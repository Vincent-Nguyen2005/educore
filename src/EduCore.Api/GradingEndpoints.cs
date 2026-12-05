using System.Security.Claims;
using EduCore.Domain;
using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EduCore.Api;

public static class GradingEndpoints
{
    public static void MapGradingEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/grading").RequireAuthorization(p => p.RequireRole("TenantAdmin", "Registrar"));
        group.MapGet("/formulas", async (TenantDbSession session, CancellationToken ct) =>
            Results.Ok(await session.RunAsync(db => db.GradingFormulas.AsNoTracking().OrderBy(x => x.Version).ToListAsync(ct), ct)));
        group.MapPost("/formulas", async (FormulaRequest request, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (http.User.IsInRole("TenantAdmin") is false) return Results.Forbid();
            if (!GradingCalculator.ValidWeights(request.AttendanceWeight, request.MidtermWeight, request.FinalWeight)) return Results.BadRequest();
            var actor = Actor(http);
            if (actor is null) return Results.Forbid();
            var item = await session.RunAsync(async db =>
            {
                await LockTenant(db, tenant.TenantId, ct);
                var version = (await db.GradingFormulas.MaxAsync(x => (int?)x.Version, ct) ?? 0) + 1;
                var formula = new GradingFormula { TenantId = tenant.TenantId, Version = version,
                    AttendanceWeight = request.AttendanceWeight, MidtermWeight = request.MidtermWeight, FinalWeight = request.FinalWeight };
                db.GradingFormulas.Add(formula);
                db.GradingAudit.Add(new GradingAudit { TenantId = tenant.TenantId, Id = Guid.NewGuid(), Version = version,
                    Action = "DraftCreated", ActorId = actor.Value });
                var published = await db.GradingFormulas.AsNoTracking().Where(x => x.Published).Select(x => (int?)x.Version).SingleOrDefaultAsync(ct);
                var entry = AdminAudit.Add(db, tenant.TenantId, actor.Value, "grading.formula.create", $"formula:v{version}",
                    new { version, publishedVersion = published, weights = new { request.AttendanceWeight, request.MidtermWeight, request.FinalWeight } });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, entry);
                return formula;
            }, ct);
            return Results.Created($"/api/grading/formulas/{item.Version}", item);
        });
        group.MapPost("/formulas/{version:int}/publish", async (int version, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (http.User.IsInRole("TenantAdmin") is false) return Results.Forbid();
            var actor = Actor(http);
            if (actor is null) return Results.Forbid();
            var found = await session.RunAsync(async db =>
            {
                await LockTenant(db, tenant.TenantId, ct);
                var item = await db.GradingFormulas.SingleOrDefaultAsync(x => x.Version == version, ct);
                if (item is null) return false;
                if (item.Published) return true;
                var previous = await db.GradingFormulas.AsNoTracking().Where(x => x.Published).SingleOrDefaultAsync(ct);
                await db.GradingFormulas.Where(x => x.Published).ExecuteUpdateAsync(s => s.SetProperty(x => x.Published, false), ct);
                item.Published = true;
                db.GradingAudit.Add(new GradingAudit { TenantId = tenant.TenantId, Id = Guid.NewGuid(), Version = version,
                    Action = "Published", ActorId = actor.Value });
                // Publishing an older immutable version is the rollback operation.
                var rollback = previous is not null && version < previous.Version;
                var entry = AdminAudit.Add(db, tenant.TenantId, actor.Value, rollback ? "grading.formula.rollback" : "grading.formula.publish",
                    $"formula:v{version}", new
                    {
                        oldVersion = previous?.Version, newVersion = version,
                        oldWeights = previous is null ? null : new { previous.AttendanceWeight, previous.MidtermWeight, previous.FinalWeight },
                        newWeights = new { item.AttendanceWeight, item.MidtermWeight, item.FinalWeight }
                    });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, entry);
                return true;
            }, ct);
            return found ? Results.Ok(new { version, published = true }) : Results.NotFound();
        });
        group.MapPost("/preview", async (ScoreRequest request, TenantDbSession session, CancellationToken ct) =>
        {
            if (!GradingCalculator.ValidScores(request.Attendance, request.Midterm, request.Final)) return Results.BadRequest();
            var formula = await session.RunAsync(db => db.GradingFormulas.AsNoTracking().SingleOrDefaultAsync(x => x.Published, ct), ct);
            return formula is null ? Results.Conflict(new { error = "No published formula" }) :
                Results.Ok(new { formula.Version, total = GradingCalculator.Calculate(formula, request.Attendance, request.Midterm, request.Final) });
        });
        group.MapPost("/results", async (ResultRequest request, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (!GradingCalculator.ValidScores(request.Attendance, request.Midterm, request.Final)) return Results.BadRequest();
            var result = await session.RunAsync(async db =>
            {
                if (!await db.Students.AnyAsync(x => x.Id == request.StudentId, ct)) return null;
                var formula = await db.GradingFormulas.AsNoTracking().SingleOrDefaultAsync(x => x.Published, ct);
                if (formula is null) return null;
                var item = new GradeResult { TenantId = tenant.TenantId, Id = Guid.NewGuid(), StudentId = request.StudentId,
                    FormulaVersion = formula.Version, Attendance = request.Attendance, Midterm = request.Midterm,
                    Final = request.Final, Total = GradingCalculator.Calculate(formula, request.Attendance, request.Midterm, request.Final) };
                db.GradeResults.Add(item); await db.SaveChangesAsync(ct); return item;
            }, ct);
            return result is null ? Results.NotFound() : Results.Created($"/api/grading/results/{result.Id}", result);
        });
        group.MapGet("/results/{id:guid}", async (Guid id, TenantDbSession session, CancellationToken ct) =>
        {
            var result = await session.RunAsync(db => db.GradeResults.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        });
    }

    private static Guid? Actor(HttpContext http)
    {
        var value = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.User.FindFirstValue("sub");
        return Guid.TryParse(value, out var id) ? id : null;
    }

    private static Task LockTenant(EduCoreDbContext db, Guid tenantId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({tenantId.ToString()}, 0))", ct);
}

public sealed record FormulaRequest(decimal AttendanceWeight, decimal MidtermWeight, decimal FinalWeight);
public sealed record ScoreRequest(decimal Attendance, decimal Midterm, decimal Final);
public sealed record ResultRequest(Guid StudentId, decimal Attendance, decimal Midterm, decimal Final);
