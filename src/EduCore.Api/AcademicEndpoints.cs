using System.Net.Mail;
using EduCore.Domain;
using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EduCore.Api;

public static class AcademicEndpoints
{
    public static void MapAcademicEndpoints(this WebApplication app)
    {
        var lecturers = app.MapGroup("/api/lecturers").RequireAuthorization(policy => policy.RequireRole("TenantAdmin", "Registrar"));
        lecturers.MapGet("/", async (TenantDbSession session, CancellationToken ct) =>
            Results.Ok(await session.RunAsync(db => db.Lecturers.AsNoTracking().OrderBy(x => x.EmployeeNumber).Take(200).ToListAsync(ct), ct)));
        lecturers.MapGet("/{id:guid}", async (Guid id, TenantDbSession session, CancellationToken ct) =>
        {
            var item = await session.RunAsync(db => db.Lecturers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct), ct);
            return item is null ? Results.NotFound() : Results.Ok(item);
        });
        lecturers.MapPost("/", async (LecturerRequest request, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (!Valid(request)) return Results.BadRequest();
            var item = new Lecturer { Id = Guid.NewGuid(), TenantId = tenant.TenantId,
                EmployeeNumber = request.EmployeeNumber.Trim(), FullName = request.FullName.Trim(), Email = request.Email.Trim().ToLowerInvariant() };
            await session.RunAsync(async db => { db.Lecturers.Add(item); await db.SaveChangesAsync(ct); return true; }, ct);
            return Results.Created($"/api/lecturers/{item.Id}", item);
        });
        lecturers.MapPut("/{id:guid}", async (Guid id, LecturerRequest request, TenantDbSession session, CancellationToken ct) =>
        {
            if (!Valid(request)) return Results.BadRequest();
            var found = await session.RunAsync(async db =>
            {
                var item = await db.Lecturers.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (item is null) return false;
                item.EmployeeNumber = request.EmployeeNumber.Trim();
                item.FullName = request.FullName.Trim();
                item.Email = request.Email.Trim().ToLowerInvariant();
                await db.SaveChangesAsync(ct);
                return true;
            }, ct);
            return found ? Results.NoContent() : Results.NotFound();
        });
        lecturers.MapDelete("/{id:guid}", async (Guid id, TenantDbSession session, CancellationToken ct) =>
        {
            var found = await session.RunAsync(async db =>
            {
                var item = await db.Lecturers.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (item is null) return false;
                db.Lecturers.Remove(item);
                await db.SaveChangesAsync(ct);
                return true;
            }, ct);
            return found ? Results.NoContent() : Results.NotFound();
        });

        var semesters = app.MapGroup("/api/semesters").RequireAuthorization(policy => policy.RequireRole("TenantAdmin", "Registrar"));
        semesters.MapGet("/", async (TenantDbSession session, CancellationToken ct) =>
            Results.Ok(await session.RunAsync(db => db.Semesters.AsNoTracking().OrderByDescending(x => x.StartsOn).Take(200).ToListAsync(ct), ct)));
        semesters.MapGet("/{id:guid}", async (Guid id, TenantDbSession session, CancellationToken ct) =>
        {
            var item = await session.RunAsync(db => db.Semesters.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct), ct);
            return item is null ? Results.NotFound() : Results.Ok(item);
        });
        semesters.MapPost("/", async (SemesterRequest request, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (!Valid(request)) return Results.BadRequest();
            var item = new Semester { Id = Guid.NewGuid(), TenantId = tenant.TenantId,
                Code = request.Code.Trim(), Name = request.Name.Trim(), StartsOn = request.StartsOn, EndsOn = request.EndsOn };
            await session.RunAsync(async db => { db.Semesters.Add(item); await db.SaveChangesAsync(ct); return true; }, ct);
            return Results.Created($"/api/semesters/{item.Id}", item);
        });
        semesters.MapPut("/{id:guid}", async (Guid id, SemesterRequest request, TenantDbSession session, CancellationToken ct) =>
        {
            if (!Valid(request)) return Results.BadRequest();
            var found = await session.RunAsync(async db =>
            {
                var item = await db.Semesters.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (item is null) return false;
                item.Code = request.Code.Trim();
                item.Name = request.Name.Trim();
                item.StartsOn = request.StartsOn;
                item.EndsOn = request.EndsOn;
                await db.SaveChangesAsync(ct);
                return true;
            }, ct);
            return found ? Results.NoContent() : Results.NotFound();
        });
        semesters.MapDelete("/{id:guid}", async (Guid id, TenantDbSession session, CancellationToken ct) =>
        {
            var found = await session.RunAsync(async db =>
            {
                var item = await db.Semesters.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (item is null) return false;
                db.Semesters.Remove(item);
                await db.SaveChangesAsync(ct);
                return true;
            }, ct);
            return found ? Results.NoContent() : Results.NotFound();
        });
    }

    private static bool Valid(LecturerRequest request) =>
        !string.IsNullOrWhiteSpace(request.EmployeeNumber) && request.EmployeeNumber.Length <= 64 &&
        !string.IsNullOrWhiteSpace(request.FullName) && request.FullName.Length <= 200 &&
        !string.IsNullOrWhiteSpace(request.Email) && request.Email.Length <= 200 &&
        MailAddress.TryCreate(request.Email, out _);

    private static bool Valid(SemesterRequest request) =>
        !string.IsNullOrWhiteSpace(request.Code) && request.Code.Length <= 64 &&
        !string.IsNullOrWhiteSpace(request.Name) && request.Name.Length <= 200 &&
        request.StartsOn != default && request.EndsOn >= request.StartsOn;
}

public sealed record LecturerRequest(string EmployeeNumber, string FullName, string Email);
public sealed record SemesterRequest(string Code, string Name, DateOnly StartsOn, DateOnly EndsOn);
