using System.Globalization;
using System.Security.Claims;
using System.Text;
using EduCore.Domain;
using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EduCore.Api;

/// <summary>Who may see or manage a class section. Identity comes from the validated JWT only; RLS scopes the tenant.</summary>
public static class ClassAccess
{
    public static bool IsAdmin(HttpContext http) => http.User.IsInRole("TenantAdmin");
    public static string Email(HttpContext http) =>
        (http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.FindFirstValue("email") ?? "").ToLowerInvariant();
    public static Guid? StudentId(HttpContext http) => Guid.TryParse(http.User.FindFirstValue("student_id"), out var id) ? id : null;

    /// <summary>TenantAdmin/Registrar: every class of the tenant. Lecturer: classes taught by the lecturer with the same email.</summary>
    public static IQueryable<ClassSection> Visible(EduCoreDbContext db, HttpContext http)
    {
        if (IsAdmin(http) || http.User.IsInRole("Registrar")) return db.ClassSections;
        if (!http.User.IsInRole("Lecturer")) return db.ClassSections.Where(_ => false);
        var email = Email(http);
        return db.ClassSections.Where(c => db.Lecturers.Any(l => l.Id == c.LecturerId && l.Email == email));
    }

    /// <summary>Write access to class content (materials, assignments, exams, grades): TenantAdmin or the class lecturer.</summary>
    public static IQueryable<ClassSection> Manageable(EduCoreDbContext db, HttpContext http) =>
        http.User.IsInRole("Registrar") && !IsAdmin(http) ? db.ClassSections.Where(_ => false) : Visible(db, http);

    public static Task<bool> CanManage(EduCoreDbContext db, HttpContext http, Guid classId, CancellationToken ct) =>
        Manageable(db, http).AnyAsync(c => c.Id == classId, ct);

    public static Task<bool> IsEnrolled(EduCoreDbContext db, Guid studentId, Guid classId, CancellationToken ct) =>
        db.Enrollments.AnyAsync(e => e.ClassId == classId && e.StudentId == studentId, ct);

    public static async Task<bool> CanRead(EduCoreDbContext db, HttpContext http, Guid classId, CancellationToken ct) =>
        StudentId(http) is Guid sid && http.User.IsInRole("Student")
            ? await IsEnrolled(db, sid, classId, ct)
            : await Visible(db, http).AnyAsync(c => c.Id == classId, ct);
}

public static class LearningEndpoints
{
    private static readonly string[] Staff = ["TenantAdmin", "Lecturer", "Registrar"];
    private static readonly string[] StaffAndStudents = ["TenantAdmin", "Lecturer", "Registrar", "Student"];

    public static void MapLearningEndpoints(this WebApplication app)
    {
        var classes = app.MapGroup("/api/classes");
        classes.MapGet("/", async (HttpContext http, TenantDbSession session, CancellationToken ct) =>
            Results.Ok(await session.RunAsync(db =>
                (from c in ClassAccess.Visible(db, http)
                 join co in db.Courses on c.CourseId equals co.Id
                 join se in db.Semesters on c.SemesterId equals se.Id
                 orderby c.Code
                 select new
                 {
                     c.Id, c.Code, c.Name, c.CourseId, courseCode = co.Code, courseTitle = co.Title, c.SemesterId, semesterName = se.Name,
                     c.LecturerId, lecturerName = db.Lecturers.Where(l => l.Id == c.LecturerId).Select(l => l.FullName).FirstOrDefault(),
                     students = db.Enrollments.Count(e => e.ClassId == c.Id)
                 }).ToListAsync(ct), ct)))
            .RequireAuthorization(p => p.RequireRole(Staff));
        classes.MapPost("/", async (ClassRequest request, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (!Valid(request) || AdminAudit.UserId(http.User) is not Guid actor) return Results.BadRequest();
            var item = new ClassSection { TenantId = tenant.TenantId, Id = Guid.NewGuid(), CourseId = request.CourseId, SemesterId = request.SemesterId,
                LecturerId = request.LecturerId, Code = request.Code.Trim(), Name = request.Name.Trim() };
            var result = await session.RunAsync(async db =>
            {
                if (!await References(db, request, ct)) return 400;
                if (await db.ClassSections.AnyAsync(x => x.Code == item.Code, ct)) return 409;
                db.ClassSections.Add(item);
                AdminAudit.Expose(http, AdminAudit.Add(db, tenant.TenantId, actor, "class.create", $"class:{item.Code}", new { item.Id, item.Code, item.Name, item.CourseId, item.SemesterId, item.LecturerId }));
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return 201;
            }, ct);
            return result switch { 201 => Results.Created($"/api/classes/{item.Id}", item), 409 => Results.Conflict(), _ => Results.BadRequest() };
        }).RequireAuthorization(p => p.RequireRole("TenantAdmin"));
        classes.MapPut("/{id:guid}", async (Guid id, ClassRequest request, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (!Valid(request) || AdminAudit.UserId(http.User) is not Guid actor) return Results.BadRequest();
            var result = await session.RunAsync(async db =>
            {
                var item = await db.ClassSections.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (item is null) return 404;
                if (!await References(db, request, ct)) return 400;
                var before = new { item.Code, item.Name, item.CourseId, item.SemesterId, item.LecturerId };
                item.Code = request.Code.Trim(); item.Name = request.Name.Trim(); item.CourseId = request.CourseId;
                item.SemesterId = request.SemesterId; item.LecturerId = request.LecturerId;
                AdminAudit.Add(db, tenant.TenantId, actor, "class.update", $"class:{item.Code}", new { id, before, after = new { item.Code, item.Name, item.CourseId, item.SemesterId, item.LecturerId } });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return 204;
            }, ct);
            return Status(result);
        }).RequireAuthorization(p => p.RequireRole("TenantAdmin"));
        classes.MapDelete("/{id:guid}", async (Guid id, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (AdminAudit.UserId(http.User) is not Guid actor) return Results.BadRequest();
            var result = await session.RunAsync(async db =>
            {
                var item = await db.ClassSections.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (item is null) return 404;
                if (await db.Exams.AnyAsync(e => e.ClassId == id, ct)) return 409;
                db.ClassSections.Remove(item);
                AdminAudit.Add(db, tenant.TenantId, actor, "class.delete", $"class:{item.Code}", new { id, item.Code, item.Name });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return 204;
            }, ct);
            return Status(result);
        }).RequireAuthorization(p => p.RequireRole("TenantAdmin"));

        classes.MapGet("/{id:guid}/students", async (Guid id, HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            var rows = await session.RunAsync(async db =>
                !await ClassAccess.Visible(db, http).AnyAsync(c => c.Id == id, ct) ? null :
                await (from e in db.Enrollments join s in db.Students on e.StudentId equals s.Id
                       where e.ClassId == id orderby s.StudentNumber
                       select new { s.Id, s.StudentNumber, s.FullName, e.EnrolledAt }).ToListAsync(ct), ct);
            return rows is null ? Results.NotFound() : Results.Ok(rows);
        }).RequireAuthorization(p => p.RequireRole(Staff));
        classes.MapPost("/{id:guid}/enrollments", async (Guid id, EnrollRequest request, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (request.StudentIds is not { Length: > 0 and <= 500 } || AdminAudit.UserId(http.User) is not Guid actor) return Results.BadRequest();
            var added = await session.RunAsync(async db =>
            {
                var item = await db.ClassSections.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
                if (item is null) return -1;
                var ids = request.StudentIds.Distinct().ToArray();
                var valid = await db.Students.Where(s => ids.Contains(s.Id)).Select(s => s.Id).ToListAsync(ct);
                var existing = await db.Enrollments.Where(e => e.ClassId == id && valid.Contains(e.StudentId)).Select(e => e.StudentId).ToListAsync(ct);
                var fresh = valid.Except(existing).ToList();
                foreach (var sid in fresh) db.Enrollments.Add(new Enrollment { TenantId = tenant.TenantId, ClassId = id, StudentId = sid });
                AdminAudit.Add(db, tenant.TenantId, actor, "enrollment.add", $"class:{item.Code}", new { classId = id, added = fresh.Count, studentIds = fresh });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return fresh.Count;
            }, ct);
            return added < 0 ? Results.NotFound() : Results.Ok(new { added });
        }).RequireAuthorization(p => p.RequireRole("TenantAdmin"));
        classes.MapDelete("/{id:guid}/enrollments/{studentId:guid}", async (Guid id, Guid studentId, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (AdminAudit.UserId(http.User) is not Guid actor) return Results.BadRequest();
            var result = await session.RunAsync(async db =>
            {
                var enrollment = await db.Enrollments.SingleOrDefaultAsync(e => e.ClassId == id && e.StudentId == studentId, ct);
                if (enrollment is null) return 404;
                db.Enrollments.Remove(enrollment);
                AdminAudit.Add(db, tenant.TenantId, actor, "enrollment.remove", $"class:{id}", new { classId = id, studentId });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return 204;
            }, ct);
            return Status(result);
        }).RequireAuthorization(p => p.RequireRole("TenantAdmin"));

        MapMaterials(app, classes);
        MapAssignments(app, classes);
        MapGradebook(app, classes);
        MapRisk(app);
    }

    // ---------- Materials ----------
    private static void MapMaterials(WebApplication app, RouteGroupBuilder classes)
    {
        classes.MapGet("/{id:guid}/materials", async (Guid id, HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            var rows = await session.RunAsync(async db => !await ClassAccess.CanRead(db, http, id, ct) ? null :
                await db.ClassMaterials.AsNoTracking().Where(m => m.ClassId == id).OrderByDescending(m => m.CreatedAt)
                    .Select(m => new { m.Id, m.ClassId, m.Title, m.Kind, m.Url, m.FileName, m.SizeBytes, m.ContentType, m.CreatedAt, hasFile = m.StoragePath != null })
                    .ToListAsync(ct), ct);
            return rows is null ? Results.NotFound() : Results.Ok(rows);
        }).RequireAuthorization(p => p.RequireRole(StaffAndStudents));
        classes.MapPost("/{id:guid}/materials", async (Guid id, MaterialRequest request, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 200 || request.Kind is not ("link" or "video" or "pdf") ||
                !Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || request.Url!.Length > 1000 ||
                AdminAudit.UserId(http.User) is not Guid actor) return Results.BadRequest();
            var item = new ClassMaterial { TenantId = tenant.TenantId, Id = Guid.NewGuid(), ClassId = id, Title = request.Title.Trim(), Kind = request.Kind, Url = request.Url, CreatedBy = actor };
            var result = await session.RunAsync(async db =>
            {
                if (!await ClassAccess.CanManage(db, http, id, ct)) return 404;
                db.ClassMaterials.Add(item);
                AdminAudit.Add(db, tenant.TenantId, actor, "material.create", $"class:{id}", new { item.Id, item.Title, item.Kind, item.Url });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return 201;
            }, ct);
            return result == 201 ? Results.Created($"/api/materials/{item.Id}", new { item.Id, item.Title, item.Kind, item.Url }) : Results.NotFound();
        }).RequireAuthorization(p => p.RequireRole("TenantAdmin", "Lecturer"));
        // Multipart upload, read manually (JWT bearer API: no cookies, so no antiforgery binding is involved).
        classes.MapPost("/{id:guid}/materials/upload", async (Guid id, HttpContext http, TenantContext tenant, TenantDbSession session, IConfiguration config, CancellationToken ct) =>
        {
            if (AdminAudit.UserId(http.User) is not Guid actor || !http.Request.HasFormContentType) return Results.BadRequest();
            var maxBytes = config.GetValue<long?>("Materials:MaxBytes") ?? 10 * 1024 * 1024;
            if (http.Request.ContentLength > maxBytes + 64 * 1024) return Results.StatusCode(413);
            var form = await http.Request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            var title = form["title"].ToString().Trim();
            if (file is null || file.Length == 0 || title.Length is 0 or > 200) return Results.BadRequest();
            if (file.Length > maxBytes) return Results.StatusCode(413);
            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            var kind = ext switch { ".pdf" => "pdf", ".mp4" or ".webm" => "video", _ => null };
            if (kind is null) return Results.StatusCode(415);
            var materialId = Guid.NewGuid();
            // The relative path always starts with the server-side tenant id (also enforced by a CHECK constraint).
            var relative = $"{tenant.TenantId}/{id}/{materialId}{ext}";
            var root = MaterialRoot(config);
            var allowed = await session.RunAsync(db => ClassAccess.CanManage(db, http, id, ct), ct);
            if (!allowed) return Results.NotFound();
            var full = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await using (var target = File.Create(full)) await file.CopyToAsync(target, ct);
            var item = new ClassMaterial { TenantId = tenant.TenantId, Id = materialId, ClassId = id, Title = title, Kind = kind, FileName = Path.GetFileName(file.FileName),
                StoragePath = relative, ContentType = kind == "pdf" ? "application/pdf" : ext == ".webm" ? "video/webm" : "video/mp4", SizeBytes = file.Length, CreatedBy = actor };
            await session.RunAsync(async db =>
            {
                db.ClassMaterials.Add(item);
                AdminAudit.Add(db, tenant.TenantId, actor, "material.upload", $"class:{id}", new { item.Id, item.Title, item.Kind, item.FileName, item.SizeBytes });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return true;
            }, ct);
            return Results.Created($"/api/materials/{item.Id}/file", new { item.Id, item.Title, item.Kind, item.FileName, item.SizeBytes });
        }).RequireAuthorization(p => p.RequireRole("TenantAdmin", "Lecturer"));
        app.MapGet("/api/materials/{id:guid}/file", async (Guid id, HttpContext http, TenantContext tenant, TenantDbSession session, IConfiguration config, CancellationToken ct) =>
        {
            var item = await session.RunAsync(async db =>
            {
                var m = await db.ClassMaterials.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
                return m is not null && await ClassAccess.CanRead(db, http, m.ClassId, ct) ? m : null;
            }, ct);
            // Defence in depth: besides RLS, the stored path must sit under this tenant's folder.
            if (item?.StoragePath is null || !item.StoragePath.StartsWith($"{tenant.TenantId}/", StringComparison.Ordinal) || item.StoragePath.Contains(".."))
                return Results.NotFound();
            var full = Path.Combine(MaterialRoot(config), item.StoragePath);
            return File.Exists(full) ? Results.File(full, item.ContentType ?? "application/octet-stream", item.FileName, enableRangeProcessing: true) : Results.NotFound();
        }).RequireAuthorization(p => p.RequireRole(StaffAndStudents));
        app.MapDelete("/api/materials/{id:guid}", async (Guid id, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (AdminAudit.UserId(http.User) is not Guid actor) return Results.BadRequest();
            var result = await session.RunAsync(async db =>
            {
                var m = await db.ClassMaterials.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (m is null || !await ClassAccess.CanManage(db, http, m.ClassId, ct)) return 404;
                db.ClassMaterials.Remove(m);
                AdminAudit.Add(db, tenant.TenantId, actor, "material.delete", $"class:{m.ClassId}", new { m.Id, m.Title });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return 204;
            }, ct);
            return Status(result);
        }).RequireAuthorization(p => p.RequireRole("TenantAdmin", "Lecturer"));
    }

    private static string MaterialRoot(IConfiguration config) =>
        Path.GetFullPath(config["Materials:Root"] ?? Path.Combine(AppContext.BaseDirectory, "materials"));

    // ---------- Assignments + plagiarism ----------
    private static void MapAssignments(WebApplication app, RouteGroupBuilder classes)
    {
        classes.MapGet("/{id:guid}/assignments", async (Guid id, HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            var studentId = http.User.IsInRole("Student") ? ClassAccess.StudentId(http) : null;
            var rows = await session.RunAsync(async db => !await ClassAccess.CanRead(db, http, id, ct) ? null :
                await db.Assignments.AsNoTracking().Where(a => a.ClassId == id).OrderBy(a => a.DueAt)
                    .Select(a => new
                    {
                        a.Id, a.ClassId, a.Title, a.Description, a.DueAt,
                        submissions = db.AssignmentSubmissions.Count(s => s.AssignmentId == a.Id),
                        mine = studentId == null ? null : db.AssignmentSubmissions.Where(s => s.AssignmentId == a.Id && s.StudentId == studentId)
                            .Select(s => new { s.Id, s.SubmittedAt, s.PlagiarismStatus, s.Similarity }).FirstOrDefault()
                    }).ToListAsync(ct), ct);
            return rows is null ? Results.NotFound() : Results.Ok(rows);
        }).RequireAuthorization(p => p.RequireRole(StaffAndStudents));
        classes.MapPost("/{id:guid}/assignments", async (Guid id, AssignmentRequest request, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 200 || (request.Description?.Length ?? 0) > 4000 ||
                request.DueAt == default || AdminAudit.UserId(http.User) is not Guid actor) return Results.BadRequest();
            var item = new Assignment { TenantId = tenant.TenantId, Id = Guid.NewGuid(), ClassId = id, Title = request.Title.Trim(), Description = request.Description?.Trim() ?? "", DueAt = request.DueAt, CreatedBy = actor };
            var ok = await session.RunAsync(async db =>
            {
                if (!await ClassAccess.CanManage(db, http, id, ct)) return false;
                db.Assignments.Add(item);
                AdminAudit.Add(db, tenant.TenantId, actor, "assignment.create", $"class:{id}", new { item.Id, item.Title, item.DueAt });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return true;
            }, ct);
            return ok ? Results.Created($"/api/assignments/{item.Id}", item) : Results.NotFound();
        }).RequireAuthorization(p => p.RequireRole("TenantAdmin", "Lecturer"));
        app.MapGet("/api/assignments/{id:guid}/submissions", async (Guid id, HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            var rows = await session.RunAsync(async db =>
            {
                var a = await db.Assignments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
                if (a is null || !await ClassAccess.Visible(db, http).AnyAsync(c => c.Id == a.ClassId, ct)) return null;
                return await (from s in db.AssignmentSubmissions join st in db.Students on s.StudentId equals st.Id
                              where s.AssignmentId == id orderby st.StudentNumber
                              select new { s.Id, s.StudentId, st.StudentNumber, st.FullName, s.SubmittedAt, s.PlagiarismStatus, s.Similarity, s.PlagiarismAttempts, s.PlagiarismError, s.CheckedAt,
                                  preview = s.Content.Length > 160 ? s.Content.Substring(0, 160) + "…" : s.Content }).ToListAsync(ct);
            }, ct);
            return rows is null ? Results.NotFound() : Results.Ok(rows);
        }).RequireAuthorization(p => p.RequireRole(Staff));
        // Student submission: committed first, the plagiarism check is queued afterwards and never blocks or fails the submit.
        app.MapPost("/api/assignments/{id:guid}/submit", async (Guid id, AssignmentSubmitRequest request, HttpContext http, TenantContext tenant, TenantDbSession session, PlagiarismQueue queue, CancellationToken ct) =>
        {
            var studentId = ClassAccess.StudentId(http);
            if (studentId is null || string.IsNullOrWhiteSpace(request.Content) || request.Content.Length > 20000) return Results.BadRequest();
            var saved = await session.RunAsync(async db =>
            {
                var a = await db.Assignments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
                if (a is null || !await ClassAccess.IsEnrolled(db, studentId.Value, a.ClassId, ct)) return null;
                var existing = await db.AssignmentSubmissions.SingleOrDefaultAsync(s => s.AssignmentId == id && s.StudentId == studentId, ct);
                if (existing is null)
                {
                    existing = new AssignmentSubmission { TenantId = tenant.TenantId, Id = Guid.NewGuid(), AssignmentId = id, StudentId = studentId.Value, Content = request.Content };
                    db.AssignmentSubmissions.Add(existing);
                }
                else
                {
                    existing.Content = request.Content; existing.SubmittedAt = DateTimeOffset.UtcNow; existing.PlagiarismStatus = "Pending";
                    existing.Similarity = null; existing.PlagiarismAttempts = 0; existing.PlagiarismError = null; existing.CheckedAt = null;
                }
                await db.SaveChangesAsync(ct);
                return existing;
            }, ct);
            if (saved is null) return Results.NotFound();
            var queued = await queue.TryPublishAsync(tenant.TenantId, saved.Id);
            return Results.Created($"/api/assignments/{id}/submissions/{saved.Id}", new { saved.Id, saved.SubmittedAt, saved.PlagiarismStatus, queued });
        }).RequireAuthorization(p => p.RequireRole("Student"));
        app.MapGet("/api/my/classes", async (HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            var studentId = ClassAccess.StudentId(http);
            if (studentId is null) return Results.Forbid();
            return Results.Ok(await session.RunAsync(db =>
                (from e in db.Enrollments join c in db.ClassSections on e.ClassId equals c.Id join co in db.Courses on c.CourseId equals co.Id
                 where e.StudentId == studentId orderby c.Code
                 select new { c.Id, c.Code, c.Name, courseTitle = co.Title,
                     lecturerName = db.Lecturers.Where(l => l.Id == c.LecturerId).Select(l => l.FullName).FirstOrDefault() }).ToListAsync(ct), ct));
        }).RequireAuthorization(p => p.RequireRole("Student"));
    }

    // ---------- Gradebook ----------
    private static void MapGradebook(WebApplication app, RouteGroupBuilder classes)
    {
        classes.MapGet("/{id:guid}/gradebook", async (Guid id, HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            var book = await session.RunAsync(db => Gradebook.BuildAsync(db, http, id, ct), ct);
            return book is null ? Results.NotFound() : Results.Ok(book);
        }).RequireAuthorization(p => p.RequireRole(Staff));
        classes.MapGet("/{id:guid}/gradebook.csv", async (Guid id, HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            var book = await session.RunAsync(db => Gradebook.BuildAsync(db, http, id, ct), ct);
            if (book is null) return Results.NotFound();
            static string F(decimal? v) => v?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
            static string Q(string v) => $"\"{v.Replace("\"", "\"\"")}\"";
            var csv = new StringBuilder();
            csv.AppendLine($"# Lớp {book.ClassCode} – {book.ClassName}; công thức v{book.Formula?.Version} ({book.Formula?.Description}); xuất lúc {DateTimeOffset.UtcNow:O}");
            csv.AppendLine(string.Join(',', new[] { "MSSV", "Họ tên", "Chuyên cần", "Giữa kỳ", "Cuối kỳ" }.Concat(book.Exams.Select(e => e.Title)).Concat(["Tổng", "Dự kiến", "Version công thức"]).Select(Q)));
            foreach (var r in book.Rows)
                csv.AppendLine(string.Join(',', new[] { Q(r.StudentNumber), Q(r.FullName), F(r.Attendance), F(r.Midterm), F(r.Final) }
                    .Concat(book.Exams.Select(e => F(r.ExamScores.GetValueOrDefault(e.Id))))
                    .Concat([F(r.Total), r.Projected ? "x" : "", book.Formula?.Version.ToString() ?? ""])));
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
            return Results.File(bytes, "text/csv; charset=utf-8", $"bang-diem-{book.ClassCode.Replace(' ', '-')}-v{book.Formula?.Version}.csv");
        }).RequireAuthorization(p => p.RequireRole(Staff));
        classes.MapPut("/{id:guid}/grades/{studentId:guid}", async (Guid id, Guid studentId, GradeRequest request, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            static bool Ok(decimal? v) => v is null or (>= 0 and <= 10);
            if (!Ok(request.Attendance) || !Ok(request.Midterm) || !Ok(request.Final) || AdminAudit.UserId(http.User) is not Guid actor) return Results.BadRequest();
            var result = await session.RunAsync(async db =>
            {
                if (!await ClassAccess.CanManage(db, http, id, ct) || !await ClassAccess.IsEnrolled(db, studentId, id, ct)) return 404;
                var grade = await db.ClassGrades.SingleOrDefaultAsync(g => g.ClassId == id && g.StudentId == studentId, ct);
                var before = grade is null ? null : new { grade.Attendance, grade.Midterm, grade.Final };
                if (grade is null) db.ClassGrades.Add(grade = new ClassGrade { TenantId = tenant.TenantId, ClassId = id, StudentId = studentId });
                grade.Attendance = request.Attendance; grade.Midterm = request.Midterm; grade.Final = request.Final; grade.UpdatedAt = DateTimeOffset.UtcNow;
                var number = await db.Students.Where(s => s.Id == studentId).Select(s => s.StudentNumber).SingleAsync(ct);
                AdminAudit.Add(db, tenant.TenantId, actor, "grade.update", $"student:{number}", new { classId = id, studentId, before, after = new { request.Attendance, request.Midterm, request.Final },
                    summary = $"{number}: CC {request.Attendance?.ToString() ?? "—"} · GK {request.Midterm?.ToString() ?? "—"} · CK {request.Final?.ToString() ?? "—"}" });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return 204;
            }, ct);
            return Status(result);
        }).RequireAuthorization(p => p.RequireRole("TenantAdmin", "Lecturer"));
    }

    // ---------- Risk ----------
    private static void MapRisk(WebApplication app)
    {
        app.MapGet("/api/risk", async (HttpContext http, TenantDbSession session, CancellationToken ct) =>
            Results.Ok(await session.RunAsync(async db =>
            {
                var rule = await RiskService.RuleAsync(db, ct);
                return new { rule = new { rule.MinProjected, rule.MaxAbsencePct, rule.MaxMissing }, items = await RiskService.EvaluateAsync(db, ClassAccess.Visible(db, http), rule, ct) };
            }, ct))).RequireAuthorization(p => p.RequireRole(Staff));
        app.MapGet("/api/risk/rules", async (TenantDbSession session, CancellationToken ct) =>
            Results.Ok(await session.RunAsync(async db => { var r = await RiskService.RuleAsync(db, ct); return new { r.MinProjected, r.MaxAbsencePct, r.MaxMissing }; }, ct)))
            .RequireAuthorization(p => p.RequireRole(Staff));
        app.MapPut("/api/risk/rules", async (RiskRuleRequest request, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (request.MinProjected is < 0 or > 10 || request.MaxAbsencePct is < 0 or > 100 || request.MaxMissing is < 1 or > 50 ||
                AdminAudit.UserId(http.User) is not Guid actor) return Results.BadRequest();
            await session.RunAsync(async db =>
            {
                var rule = await db.RiskRules.SingleOrDefaultAsync(ct);
                var before = rule is null ? null : new { rule.MinProjected, rule.MaxAbsencePct, rule.MaxMissing };
                if (rule is null) db.RiskRules.Add(rule = new RiskRule { TenantId = tenant.TenantId });
                rule.MinProjected = request.MinProjected; rule.MaxAbsencePct = request.MaxAbsencePct; rule.MaxMissing = request.MaxMissing; rule.UpdatedAt = DateTimeOffset.UtcNow;
                AdminAudit.Add(db, tenant.TenantId, actor, "risk.rules.update", "risk-rules", new { before, after = request,
                    summary = $"Điểm dự kiến < {request.MinProjected} · vắng > {request.MaxAbsencePct}% · thiếu ≥ {request.MaxMissing} bài" });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return true;
            }, ct);
            return Results.NoContent();
        }).RequireAuthorization(p => p.RequireRole("TenantAdmin"));
    }

    private static IResult Status(int code) => code switch { 204 => Results.NoContent(), 404 => Results.NotFound(), 409 => Results.Conflict(), _ => Results.BadRequest() };

    private static bool Valid(ClassRequest r) => r.CourseId != Guid.Empty && r.SemesterId != Guid.Empty &&
        !string.IsNullOrWhiteSpace(r.Code) && r.Code.Length <= 64 && !string.IsNullOrWhiteSpace(r.Name) && r.Name.Length <= 200;

    private static async Task<bool> References(EduCoreDbContext db, ClassRequest r, CancellationToken ct) =>
        await db.Courses.AnyAsync(x => x.Id == r.CourseId, ct) && await db.Semesters.AnyAsync(x => x.Id == r.SemesterId, ct) &&
        (r.LecturerId is null || await db.Lecturers.AnyAsync(x => x.Id == r.LecturerId, ct));
}

public static class Gradebook
{
    public sealed record ExamColumn(Guid Id, string Title);
    public sealed record Row(Guid StudentId, string StudentNumber, string FullName, decimal? Attendance, decimal? Midterm, decimal? Final,
        Dictionary<Guid, decimal> ExamScores, decimal? Total, bool Projected);
    public sealed record FormulaInfo(int Version, string Description);
    public sealed record Book(Guid ClassId, string ClassCode, string ClassName, FormulaInfo? Formula, List<ExamColumn> Exams, List<Row> Rows);

    public static async Task<Book?> BuildAsync(EduCoreDbContext db, HttpContext http, Guid classId, CancellationToken ct)
    {
        var cls = await ClassAccess.Visible(db, http).AsNoTracking().SingleOrDefaultAsync(c => c.Id == classId, ct);
        if (cls is null) return null;
        var formula = await db.GradingFormulas.AsNoTracking().SingleOrDefaultAsync(f => f.Published, ct);
        var students = await (from e in db.Enrollments join s in db.Students on e.StudentId equals s.Id
                              where e.ClassId == classId orderby s.StudentNumber select new { s.Id, s.StudentNumber, s.FullName }).ToListAsync(ct);
        var grades = await db.ClassGrades.AsNoTracking().Where(g => g.ClassId == classId).ToDictionaryAsync(g => g.StudentId, ct);
        var exams = await db.Exams.AsNoTracking().Where(e => e.ClassId == classId).OrderBy(e => e.OpensAt).Select(e => new ExamColumn(e.Id, e.Title)).ToListAsync(ct);
        var examIds = exams.Select(e => e.Id).ToList();
        var scores = await (from s in db.ExamSubmissions join a in db.ExamAttempts on s.AttemptId equals a.Id
                            where examIds.Contains(a.ExamId) && s.Score != null && s.MaxScore > 0
                            select new { a.ExamId, s.StudentId, s.Score, s.MaxScore }).ToListAsync(ct);
        var rows = students.Select(s =>
        {
            grades.TryGetValue(s.Id, out var g);
            var examScores = scores.Where(x => x.StudentId == s.Id).ToDictionary(x => x.ExamId, x => Math.Round(x.Score!.Value / x.MaxScore!.Value * 10m, 2));
            var (total, projected) = GradeMath.Total(formula, g?.Attendance, g?.Midterm, g?.Final);
            return new Row(s.Id, s.StudentNumber, s.FullName, g?.Attendance, g?.Midterm, g?.Final, examScores, total, projected);
        }).ToList();
        return new Book(cls.Id, cls.Code, cls.Name, formula is null ? null : new FormulaInfo(formula.Version, GradeMath.Describe(formula)), exams, rows);
    }
}

public static class GradeMath
{
    /// <summary>Total with the tenant's current formula. A missing final is projected from the midterm (documented rule).</summary>
    public static (decimal? Total, bool Projected) Total(GradingFormula? formula, decimal? attendance, decimal? midterm, decimal? final)
    {
        if (formula is null || attendance is null || midterm is null) return (null, false);
        var projected = final is null;
        return (FormulaEngine.Evaluate(formula, attendance.Value, midterm.Value, final ?? midterm.Value), projected);
    }

    public static string Describe(GradingFormula f) => FormulaEngine.Describe(f);
}

public static class RiskService
{
    public sealed record Item(Guid StudentId, string StudentNumber, string FullName, Guid ClassId, string ClassCode,
        decimal? Projected, decimal AbsencePct, int Missing, string[] Reasons);

    public static async Task<RiskRule> RuleAsync(EduCoreDbContext db, CancellationToken ct) =>
        await db.RiskRules.AsNoTracking().SingleOrDefaultAsync(ct) ?? new RiskRule();

    public static async Task<List<Item>> EvaluateAsync(EduCoreDbContext db, IQueryable<ClassSection> classes, RiskRule rule, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var formula = await db.GradingFormulas.AsNoTracking().SingleOrDefaultAsync(f => f.Published, ct);
        var items = new List<Item>();
        foreach (var cls in await classes.AsNoTracking().OrderBy(c => c.Code).ToListAsync(ct))
        {
            var students = await (from e in db.Enrollments join s in db.Students on e.StudentId equals s.Id
                                  where e.ClassId == cls.Id select new { s.Id, s.StudentNumber, s.FullName }).ToListAsync(ct);
            var grades = await db.ClassGrades.AsNoTracking().Where(g => g.ClassId == cls.Id).ToDictionaryAsync(g => g.StudentId, ct);
            var sessions = await db.AttendanceSessions.CountAsync(s => s.ClassId == cls.Id && s.OpenedAt <= now, ct);
            var present = await (from r in db.AttendanceRecords join s in db.AttendanceSessions on r.SessionId equals s.Id
                                 where s.ClassId == cls.Id group r by r.StudentId into g select new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
            var dueAssignments = await db.Assignments.Where(a => a.ClassId == cls.Id && a.DueAt < now).Select(a => a.Id).ToListAsync(ct);
            var submittedAssignments = await db.AssignmentSubmissions.Where(s => dueAssignments.Contains(s.AssignmentId))
                .GroupBy(s => s.StudentId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
            var closedExams = await db.Exams.Where(e => e.ClassId == cls.Id && e.Published && e.ClosesAt < now).Select(e => e.Id).ToListAsync(ct);
            var submittedExams = await (from s in db.ExamSubmissions join a in db.ExamAttempts on s.AttemptId equals a.Id
                                        where closedExams.Contains(a.ExamId) group s by s.StudentId into g select new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
            foreach (var s in students)
            {
                grades.TryGetValue(s.Id, out var g);
                var (projected, _) = GradeMath.Total(formula, g?.Attendance, g?.Midterm, g?.Final);
                var absence = sessions == 0 ? 0m : Math.Round(100m * (sessions - present.GetValueOrDefault(s.Id)) / sessions, 1);
                var missing = dueAssignments.Count - submittedAssignments.GetValueOrDefault(s.Id) + closedExams.Count - submittedExams.GetValueOrDefault(s.Id);
                var reasons = new List<string>();
                if (projected is not null && projected < rule.MinProjected) reasons.Add($"Điểm dự kiến {projected:0.##} < {rule.MinProjected:0.##}");
                if (absence > rule.MaxAbsencePct) reasons.Add($"Vắng {absence:0.#}% > {rule.MaxAbsencePct:0.#}%");
                if (missing >= rule.MaxMissing) reasons.Add($"Không nộp {missing} bài (≥ {rule.MaxMissing})");
                if (reasons.Count > 0) items.Add(new Item(s.Id, s.StudentNumber, s.FullName, cls.Id, cls.Code, projected, absence, missing, reasons.ToArray()));
            }
        }
        return items;
    }
}

public sealed record ClassRequest(Guid CourseId, Guid SemesterId, Guid? LecturerId, string Code, string Name);
public sealed record EnrollRequest(Guid[] StudentIds);
public sealed record MaterialRequest(string Title, string Kind, string? Url);
public sealed record AssignmentRequest(string Title, string? Description, DateTimeOffset DueAt);
public sealed record AssignmentSubmitRequest(string Content);
public sealed record GradeRequest(decimal? Attendance, decimal? Midterm, decimal? Final);
public sealed record RiskRuleRequest(decimal MinProjected, decimal MaxAbsencePct, int MaxMissing);
