using System.Security.Claims;
using Npgsql;
using NpgsqlTypes;
using Microsoft.EntityFrameworkCore.Storage;
using System.Text.Json;
using EduCore.Domain;
using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EduCore.Api;

public static class ExamEndpoints
{
    public static void MapExamEndpoints(this WebApplication app)
    {
        var admin = app.MapGroup("/api/exams").RequireAuthorization(p => p.RequireRole("TenantAdmin", "Lecturer"));
        admin.MapGet("/", async (HttpContext http, TenantDbSession session, CancellationToken ct) =>
            Results.Ok(await session.RunAsync(db =>
                (from e in ManageableExams(db, http)
                 orderby e.OpensAt descending
                 select new
                 {
                     e.Id, e.Title, e.OpensAt, e.ClosesAt, e.DurationMinutes, e.Published, e.ClassId,
                     classCode = db.ClassSections.Where(c => c.Id == e.ClassId).Select(c => c.Code).FirstOrDefault(),
                     questions = db.Questions.Count(q => q.ExamId == e.Id),
                     attempts = db.ExamAttempts.Count(a => a.ExamId == e.Id),
                     submitted = db.ExamAttempts.Count(a => a.ExamId == e.Id && a.Status == "Submitted")
                 }).Take(200).ToListAsync(ct), ct)));
        admin.MapPost("/", async (CreateExam request, HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 200 || request.ClosesAt <= request.OpensAt ||
                request.DurationMinutes is < 1 or > 600) return Results.BadRequest();
            if (request.ClassId is null && !http.User.IsInRole("TenantAdmin")) return Results.BadRequest();
            var exam = new Exam { TenantId = tenant.TenantId, Id = Guid.NewGuid(), Title = request.Title.Trim(), OpensAt = request.OpensAt, ClosesAt = request.ClosesAt,
                ClassId = request.ClassId, DurationMinutes = request.DurationMinutes ?? 60, Published = request.Published ?? request.ClassId is null };
            var ok = await session.RunAsync(async db =>
            {
                if (request.ClassId is Guid classId && !await ClassAccess.CanManage(db, http, classId, ct)) return false;
                db.Exams.Add(exam);
                if (AdminAudit.UserId(http.User) is Guid actor)
                    AdminAudit.Add(db, tenant.TenantId, actor, "exam.create", $"exam:{exam.Title}", new { exam.Id, exam.Title, exam.ClassId, exam.OpensAt, exam.ClosesAt, exam.DurationMinutes, exam.Published });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return true;
            }, ct);
            return ok ? Results.Created($"/api/exams/{exam.Id}", exam) : Results.NotFound();
        });
        admin.MapGet("/{examId:guid}", async (Guid examId, HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            var result = await session.RunAsync(async db =>
            {
                var exam = await ManageableExams(db, http).AsNoTracking().SingleOrDefaultAsync(x => x.Id == examId, ct);
                if (exam is null) return null;
                var questions = await db.Questions.AsNoTracking().Where(q => q.ExamId == examId).OrderBy(q => q.Id).ToListAsync(ct);
                return new { exam, questions = questions.Select(q => new { q.Id, q.Prompt, options = JsonSerializer.Deserialize<JsonElement>(q.Options), q.CorrectAnswer, q.Multiple, q.Points }) };
            }, ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        });
        admin.MapPost("/{examId:guid}/questions", async (Guid examId, CreateQuestion request, HttpContext http, TenantContext tenant, TenantDbSession session, RedisExamCache cache, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Prompt) || request.Prompt.Length > 2000) return Results.BadRequest();
            string options = "[]"; string? correct = null;
            if (request.Options is { Length: > 0 })
            {
                if (request.Options.Length is < 2 or > 8 || request.Options.Any(o => string.IsNullOrWhiteSpace(o) || o.Length > 300)) return Results.BadRequest();
                var keys = request.Options.Select((_, i) => ((char)('A' + i)).ToString()).ToArray();
                correct = ExamGrader.Normalize(request.CorrectAnswer);
                if (correct.Length == 0 || correct.Split(',').Any(k => !keys.Contains(k))) return Results.BadRequest();
                options = JsonSerializer.Serialize(request.Options.Select((text, i) => new { key = keys[i], text = text.Trim() }));
            }
            if (request.Points is <= 0 or > 100) return Results.BadRequest();
            var question = await session.RunAsync(async db =>
            {
                var exam = await ManageableExams(db, http).SingleOrDefaultAsync(x => x.Id == examId, ct);
                if (exam is null) return null;
                var item = new Question { TenantId = tenant.TenantId, Id = Guid.NewGuid(), ExamId = examId, Prompt = request.Prompt.Trim(),
                    Options = options, CorrectAnswer = correct, Multiple = correct?.Contains(',') == true, Points = request.Points ?? 1 };
                db.Questions.Add(item);
                if (AdminAudit.UserId(http.User) is Guid actor)
                    AdminAudit.Add(db, tenant.TenantId, actor, "exam.question.add", $"exam:{exam.Title}", new { examId, questionId = item.Id, summary = item.Prompt.Length > 80 ? item.Prompt[..80] + "…" : item.Prompt });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return item;
            }, ct);
            if (question is null) return Results.NotFound();
            await cache.InvalidateAsync(tenant.TenantId, examId);
            return Results.Created($"/api/exams/{examId}/questions/{question.Id}", question);
        });
        // Publishing makes the exam visible to the class and opens an attempt for every enrolled student.
        admin.MapPost("/{examId:guid}/publish", async (Guid examId, HttpContext http, TenantContext tenant, TenantDbSession session, RedisExamCache cache, CancellationToken ct) =>
        {
            if (AdminAudit.UserId(http.User) is not Guid actor) return Results.BadRequest();
            var result = await session.RunAsync(async db =>
            {
                var exam = await ManageableExams(db, http).SingleOrDefaultAsync(x => x.Id == examId, ct);
                if (exam is null) return (Code: 404, Attempts: 0);
                if (!await db.Questions.AnyAsync(q => q.ExamId == examId, ct)) return (Code: 409, Attempts: 0);
                exam.Published = true;
                var created = 0;
                if (exam.ClassId is Guid classId)
                {
                    var enrolled = await db.Enrollments.Where(e => e.ClassId == classId).Select(e => e.StudentId).ToListAsync(ct);
                    var existing = await db.ExamAttempts.Where(a => a.ExamId == examId).Select(a => a.StudentId).ToListAsync(ct);
                    foreach (var sid in enrolled.Except(existing))
                    {
                        db.ExamAttempts.Add(new ExamAttempt { TenantId = tenant.TenantId, Id = Guid.NewGuid(), ExamId = examId, StudentId = sid });
                        created++;
                    }
                }
                AdminAudit.Add(db, tenant.TenantId, actor, "exam.publish", $"exam:{exam.Title}", new { examId, attemptsCreated = created, summary = $"{exam.Title} · mở {created} lượt thi" });
                await db.SaveChangesAsync(ct);
                AdminAudit.Expose(http, db.AdminAuditLog.Local.LastOrDefault());
                return (Code: 200, Attempts: created);
            }, ct);
            await cache.InvalidateAsync(tenant.TenantId, examId);
            return result.Code switch { 200 => Results.Ok(new { examId, published = true, attemptsCreated = result.Attempts }), 409 => Results.Conflict(new { error = "Bài thi chưa có câu hỏi" }), _ => Results.NotFound() };
        });
        admin.MapGet("/{examId:guid}/results", async (Guid examId, HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            var rows = await session.RunAsync(async db =>
                !await ManageableExams(db, http).AnyAsync(x => x.Id == examId, ct) ? null :
                await (from a in db.ExamAttempts join st in db.Students on a.StudentId equals st.Id
                       where a.ExamId == examId orderby st.StudentNumber
                       select new
                       {
                           attemptId = a.Id, st.StudentNumber, st.FullName, a.Status,
                           score = db.ExamSubmissions.Where(s => s.AttemptId == a.Id).Select(s => s.Score).FirstOrDefault(),
                           maxScore = db.ExamSubmissions.Where(s => s.AttemptId == a.Id).Select(s => s.MaxScore).FirstOrDefault(),
                           receivedAt = db.ExamSubmissions.Where(s => s.AttemptId == a.Id).Select(s => (DateTimeOffset?)s.ReceivedAt).FirstOrDefault()
                       }).ToListAsync(ct), ct);
            return rows is null ? Results.NotFound() : Results.Ok(rows);
        });
        admin.MapPost("/{examId:guid}/attempts", [Microsoft.AspNetCore.Authorization.Authorize(Roles = "TenantAdmin")] async (Guid examId, CreateAttempt request, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            var attempt = await session.RunAsync(async db =>
            {
                if (!await db.Exams.AnyAsync(x => x.Id == examId, ct) || !await db.Students.AnyAsync(x => x.Id == request.StudentId, ct)) return null;
                var existing = await db.ExamAttempts.SingleOrDefaultAsync(x => x.ExamId == examId && x.StudentId == request.StudentId, ct);
                if (existing is not null) return existing;
                var item = new ExamAttempt { TenantId = tenant.TenantId, Id = Guid.NewGuid(), ExamId = examId, StudentId = request.StudentId };
                db.ExamAttempts.Add(item); await db.SaveChangesAsync(ct); return item;
            }, ct);
            return attempt is null ? Results.NotFound() : Results.Ok(attempt);
        });
        var users = app.MapGroup("/api/student-accounts").RequireAuthorization(p => p.RequireRole("TenantAdmin"));
        users.MapPost("/", async (CreateStudentAccount request, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (request.Password.Length < 12 || string.IsNullOrWhiteSpace(request.Email) || request.Email.Length > 200) return Results.BadRequest();
            var email = request.Email.Trim().ToLowerInvariant();
            var user = await session.RunAsync(async db =>
            {
                if (!await db.Students.AnyAsync(x => x.Id == request.StudentId, ct) || await db.Users.AnyAsync(x => x.Email == email, ct)) return null;
                var item = new AppUser { TenantId = tenant.TenantId, Id = Guid.NewGuid(), Email = email,
                    PasswordHash = PasswordService.Hash(request.Password), Role = "Student", StudentId = request.StudentId };
                db.Users.Add(item); await db.SaveChangesAsync(ct); return item;
            }, ct);
            return user is null ? Results.Conflict() : Results.Created($"/api/student-accounts/{user.Id}", new { user.Id, user.Email, user.StudentId });
        });

        var student = app.MapGroup("/api/exam-attempts").RequireAuthorization(p => p.RequireRole("Student"));
        student.MapGet("/{attemptId:guid}", async (Guid attemptId, HttpContext http, TenantContext tenant, TenantDbSession session, RedisExamCache cache, CancellationToken ct) =>
        {
            var studentId = StudentId(http);
            if (studentId is null) return Results.Forbid();
            var result = await session.RunAsync(async db =>
            {
                var attempt = await db.ExamAttempts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attemptId && x.StudentId == studentId, ct);
                if (attempt is null) return null;
                var exam = await db.Exams.AsNoTracking().SingleAsync(x => x.Id == attempt.ExamId, ct);
                return new { attempt, exam };
            }, ct);
            if (result is null) return Results.NotFound();
            var questions = await cache.GetQuestionsAsync(tenant.TenantId, result.exam.Id);
            if (questions is null)
            {
                questions = await session.RunAsync(db => db.Questions.AsNoTracking().Where(x => x.ExamId == result.exam.Id)
                    .OrderBy(x => x.Id).ToListAsync(ct), ct);
                await cache.SetQuestionsAsync(tenant.TenantId, result.exam.Id, questions);
            }
            // A buffered (write-behind) draft newer than PostgreSQL wins; the key is scoped by the server-side tenant.
            var draft = await http.RequestServices.GetRequiredService<AutosaveStore>().GetAsync(tenant.TenantId, studentId.Value, attemptId);
            if (draft is { } d && d.Revision > result.attempt.AnswerRevision && result.attempt.Status == "Open")
            {
                result.attempt.AnswerRevision = d.Revision;
                result.attempt.AnswersJson = d.Answers;
            }
            // Students never receive the answer key.
            return Results.Ok(new { result.attempt, result.exam, questions = questions.Select(q => new { q.Id, q.Prompt, options = JsonSerializer.Deserialize<JsonElement>(q.Options), q.Multiple, q.Points }) });
        });
        student.MapPut("/{attemptId:guid}/answers", async (Guid attemptId, SaveAnswers request, HttpContext http, TenantContext tenant, TenantDbSession session, AutosaveStore store, CancellationToken ct) =>
        {
            var studentId = StudentId(http);
            if (studentId is null || request.Sequence < 1 || request.Answers.ValueKind != JsonValueKind.Object) return Results.BadRequest();
            var json = request.Answers.GetRawText();
            if (json.Length > 65536) return Results.StatusCode(413);
            if (store.Enabled)
            {
                var buffered = await SaveWriteBehind(attemptId, studentId.Value, request, json, tenant, session, store, ct);
                if (buffered is not null) return buffered;
            }
            var result = await session.RunAsync(async db =>
            {
                var attempt = await db.ExamAttempts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attemptId && x.StudentId == studentId, ct);
                if (attempt is null) return (Code: 404, Revision: 0L, Applied: false);
                var userId = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.User.FindFirstValue("sub");
                if (!Guid.TryParse(userId, out var uid) || !await db.Users.AnyAsync(x => x.Id == uid && x.StudentId == studentId && x.Active && x.Role == "Student", ct))
                    return (Code: 403, Revision: 0L, Applied: false);
                var exam = await db.Exams.AsNoTracking().SingleAsync(x => x.Id == attempt.ExamId, ct);
                if (attempt.Status != "Open" || DateTimeOffset.UtcNow > exam.ClosesAt) return (Code: 409, Revision: attempt.AnswerRevision, Applied: false);
                var validIds = await db.Questions.Where(x => x.ExamId == exam.Id).Select(x => x.Id).ToListAsync(ct);
                foreach (var answer in request.Answers.EnumerateObject())
                    if (!Guid.TryParse(answer.Name, out var id) || !validIds.Contains(id) || answer.Value.ValueKind != JsonValueKind.String)
                        return (Code: 400, Revision: attempt.AnswerRevision, Applied: false);
                var updated = await db.ExamAttempts.Where(x => x.Id == attemptId && x.StudentId == studentId && x.Status == "Open" && x.AnswerRevision < request.Sequence)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.AnswersJson, json)
                        .SetProperty(x => x.AnswerRevision, request.Sequence)
                        .SetProperty(x => x.SavedAt, DateTimeOffset.UtcNow), ct);
                var revision = updated == 1 ? request.Sequence : await db.ExamAttempts.Where(x => x.Id == attemptId).Select(x => x.AnswerRevision).SingleAsync(ct);
                return (Code: 200, Revision: revision, Applied: updated == 1);
            }, ct);
            return result.Code switch
            {
                200 => Results.Ok(new { sequence = result.Revision, applied = result.Applied }), 400 => Results.BadRequest(),
                403 => Results.Forbid(), 404 => Results.NotFound(), _ => Results.Conflict()
            };
        });
        student.MapPost("/{attemptId:guid}/submit", async (Guid attemptId, SubmitExam request, HttpContext http, TenantContext tenant, EduCoreDbContext db, SubmissionMetrics metrics, CancellationToken ct) =>
        {
            var studentId = StudentId(http);
            if (studentId is null || request.IdempotencyKey == Guid.Empty || request.Answers.ValueKind != JsonValueKind.Object) return Results.BadRequest();
            var answerIds = new List<Guid>();
            foreach (var answer in request.Answers.EnumerateObject())
            {
                if (!Guid.TryParse(answer.Name, out var questionId) || answer.Value.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(answer.Value.GetString())) return Results.BadRequest();
                answerIds.Add(questionId);
            }
            if (answerIds.Count == 0 || answerIds.Count > 200) return Results.BadRequest();
            var answers = request.Answers.GetRawText();
            if (answers.Length > 65536) return Results.StatusCode(413);
            var userId = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.User.FindFirstValue("sub");
            if (!Guid.TryParse(userId, out var uid)) return Results.Forbid();
            var openStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            await db.Database.OpenConnectionAsync(ct);
            metrics.DbOpen(System.Diagnostics.Stopwatch.GetElapsedTime(openStarted).TotalMilliseconds);
            try
            {
                var connection = (NpgsqlConnection)db.Database.GetDbConnection();
                await using var command = new NpgsqlCommand(
                    "WITH tenant_context AS MATERIALIZED (SELECT set_config('app.tenant_id', @tenant_text, true)) " +
                    "SELECT public.submit_exam(@tenant,@attempt,@student,@user_id,@key,@answers) FROM tenant_context", connection);
                command.Parameters.AddWithValue("tenant_text", NpgsqlDbType.Text, tenant.TenantId.ToString());
                command.Parameters.AddWithValue("tenant", NpgsqlDbType.Uuid, tenant.TenantId);
                command.Parameters.AddWithValue("attempt", NpgsqlDbType.Uuid, attemptId);
                command.Parameters.AddWithValue("student", NpgsqlDbType.Uuid, studentId.Value);
                command.Parameters.AddWithValue("user_id", NpgsqlDbType.Uuid, uid);
                command.Parameters.AddWithValue("key", NpgsqlDbType.Uuid, request.IdempotencyKey);
                command.Parameters.AddWithValue("answers", NpgsqlDbType.Jsonb, answers);
                var txStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                var response = (string)(await command.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Missing submission result"));
                metrics.Transaction(System.Diagnostics.Stopwatch.GetElapsedTime(txStarted).TotalMilliseconds);
                using var document = JsonDocument.Parse(response);
                var root = document.RootElement;
                var code = root.GetProperty("code").GetInt32();
                var id = code == 202 ? root.GetProperty("id").GetGuid() : Guid.Empty;
                var status = code == 202 ? root.GetProperty("status").GetString() : null;
                var receivedAt = code == 202 ? root.GetProperty("receivedAt").GetDateTimeOffset() : DateTimeOffset.MinValue;
                if (code == 202) await http.RequestServices.GetRequiredService<AutosaveStore>().InvalidateMetaAsync(tenant.TenantId, attemptId);
                return code switch
                {
                    202 => Results.Accepted($"/api/exam-attempts/receipts/{id}", new { Id = id, Status = status, ReceivedAt = receivedAt }),
                    400 => Results.BadRequest(), 403 => Results.Forbid(), 404 => Results.NotFound(), _ => Results.Conflict()
                };
            }
            finally { await db.Database.CloseConnectionAsync(); }
        }).RequireRateLimiting("submissions")
          .AddEndpointFilter(async (context, next) =>
              await context.HttpContext.RequestServices.GetRequiredService<SubmissionConcurrency>().InvokeAsync(context, next));
        student.MapGet("/receipts/{receiptId:guid}", async (Guid receiptId, HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            var studentId = StudentId(http);
            if (studentId is null) return Results.Forbid();
            var result = await session.RunAsync(async db =>
            {
                var receipt = await db.SubmissionReceipts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == receiptId, ct);
                if (receipt is null) return null;
                var submission = await db.ExamSubmissions.AsNoTracking().SingleAsync(x => x.Id == receipt.SubmissionId, ct);
                return submission.StudentId == studentId ? new { receipt.Id, receipt.Status, submission.AttemptId, submission.ReceivedAt } : null;
            }, ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        });
    }

    private static IQueryable<Exam> ManageableExams(EduCoreDbContext db, HttpContext http) =>
        http.User.IsInRole("TenantAdmin") ? db.Exams : db.Exams.Where(e => ClassAccess.Manageable(db, http).Any(c => c.Id == e.ClassId));

    /// <summary>Published exams of the student's classes; an attempt is opened on first view if the student enrolled after publishing.</summary>
    public static void MapStudentExams(this WebApplication app) =>
        app.MapGet("/api/my/exams", async (HttpContext http, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var studentId = StudentId(http);
            if (studentId is null) return Results.Forbid();
            var now = DateTimeOffset.UtcNow;
            return Results.Ok(await session.RunAsync(async db =>
            {
                var exams = await (from e in db.Exams join en in db.Enrollments on e.ClassId equals en.ClassId
                                   join c in db.ClassSections on e.ClassId equals c.Id
                                   where en.StudentId == studentId && e.Published orderby e.ClosesAt
                                   select new { e.Id, e.Title, e.OpensAt, e.ClosesAt, e.DurationMinutes, classCode = (string?)c.Code }).ToListAsync(ct);
                // Exams outside a class section where staff opened an attempt for this student directly are listed too.
                var direct = await (from a in db.ExamAttempts join e in db.Exams on a.ExamId equals e.Id
                                    where a.StudentId == studentId && e.ClassId == null && e.Published
                                    select new { e.Id, e.Title, e.OpensAt, e.ClosesAt, e.DurationMinutes, classCode = (string?)null }).ToListAsync(ct);
                exams = exams.Concat(direct).DistinctBy(e => e.Id).OrderBy(e => e.ClosesAt).ToList();
                var ids = exams.Select(e => e.Id).ToList();
                var attempts = await db.ExamAttempts.Where(a => a.StudentId == studentId && ids.Contains(a.ExamId)).ToDictionaryAsync(a => a.ExamId, ct);
                foreach (var e in exams.Where(e => !attempts.ContainsKey(e.Id) && e.OpensAt <= now && e.ClosesAt > now))
                {
                    var attempt = new ExamAttempt { TenantId = tenant.TenantId, Id = Guid.NewGuid(), ExamId = e.Id, StudentId = studentId.Value };
                    db.ExamAttempts.Add(attempt); attempts[e.Id] = attempt;
                }
                await db.SaveChangesAsync(ct);
                var attemptIds = attempts.Values.Select(a => a.Id).ToList();
                var scores = await db.ExamSubmissions.Where(s => attemptIds.Contains(s.AttemptId)).ToDictionaryAsync(s => s.AttemptId, s => new { s.Score, s.MaxScore, s.Status }, ct);
                return exams.Select(e =>
                {
                    var a = attempts.GetValueOrDefault(e.Id);
                    var sc = a is null ? null : scores.GetValueOrDefault(a.Id);
                    return new { examId = e.Id, e.Title, e.classCode, e.OpensAt, e.ClosesAt, e.DurationMinutes, attemptId = a?.Id, status = a?.Status,
                        open = e.OpensAt <= now && e.ClosesAt > now, score = sc?.Score, maxScore = sc?.MaxScore, graded = sc?.Status == "Processed" };
                }).ToList();
            }, ct));
        }).RequireAuthorization(p => p.RequireRole("Student"));

    // Ambiguous ACK recovery: after a timeout or lost connection the client looks up its own receipt by the
    // Idempotency-Key it sent. RLS scopes the query to the token's tenant; the student filter scopes it to the caller.
    public static void MapReceiptLookup(this WebApplication app) =>
        app.MapGet("/api/receipts/by-key/{key:guid}", async (Guid key, HttpContext http, TenantDbSession session, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var studentId = StudentId(http);
            if (studentId is null) return Results.Forbid();
            var result = await session.RunAsync(db =>
                (from s in db.ExamSubmissions.AsNoTracking()
                 join r in db.SubmissionReceipts.AsNoTracking() on new { s.TenantId, SubmissionId = s.Id } equals new { r.TenantId, r.SubmissionId }
                 where s.IdempotencyKey == key && s.StudentId == studentId
                 select new { r.Id, r.Status, s.AttemptId, r.ReceivedAt, IdempotencyKey = key }).SingleOrDefaultAsync(ct), ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).RequireAuthorization(p => p.RequireRole("Student"));

    private static async Task<IResult?> SaveWriteBehind(Guid attemptId, Guid studentId, SaveAnswers request, string json,
        TenantContext tenant, TenantDbSession session, AutosaveStore store, CancellationToken ct)
    {
        var meta = await store.GetMetaAsync(tenant.TenantId, attemptId);
        if (meta is null)
        {
            meta = await session.RunAsync(async db =>
            {
                var attempt = await db.ExamAttempts.AsNoTracking().Where(x => x.Id == attemptId)
                    .Select(x => new { x.StudentId, x.ExamId, x.Status }).SingleOrDefaultAsync(ct);
                if (attempt is null) return null;
                var closesAt = await db.Exams.AsNoTracking().Where(x => x.Id == attempt.ExamId).Select(x => x.ClosesAt).SingleAsync(ct);
                var questionIds = await db.Questions.AsNoTracking().Where(x => x.ExamId == attempt.ExamId).Select(x => x.Id).ToArrayAsync(ct);
                return new AutosaveStore.AttemptMeta(attempt.StudentId, attempt.ExamId, attempt.Status, closesAt, questionIds);
            }, ct);
            if (meta is null) return Results.NotFound();
            await store.SetMetaAsync(tenant.TenantId, attemptId, meta);
        }
        if (meta.StudentId != studentId) return Results.NotFound();
        if (meta.Status != "Open" || DateTimeOffset.UtcNow > meta.ClosesAt) return Results.Conflict();
        foreach (var answer in request.Answers.EnumerateObject())
            if (!Guid.TryParse(answer.Name, out var id) || !meta.QuestionIds.Contains(id) || answer.Value.ValueKind != JsonValueKind.String)
                return Results.BadRequest();
        var saved = await store.SaveAsync(tenant.TenantId, studentId, attemptId, request.Sequence, json);
        return saved is null ? null : Results.Ok(new { sequence = saved.Value.Revision, applied = saved.Value.Applied, buffered = true });
    }

    private static Guid? StudentId(HttpContext http) => Guid.TryParse(http.User.FindFirstValue("student_id"), out var id) ? id : null;
}

public sealed record CreateExam(string Title, DateTimeOffset OpensAt, DateTimeOffset ClosesAt, Guid? ClassId = null, int? DurationMinutes = null, bool? Published = null);
public sealed record CreateQuestion(string Prompt, string[]? Options = null, string? CorrectAnswer = null, decimal? Points = null);
public sealed record CreateAttempt(Guid StudentId);
public sealed record CreateStudentAccount(Guid StudentId, string Email, string Password);
public sealed record SubmitExam(Guid IdempotencyKey, JsonElement Answers);
public sealed record SaveAnswers(long Sequence, JsonElement Answers);
