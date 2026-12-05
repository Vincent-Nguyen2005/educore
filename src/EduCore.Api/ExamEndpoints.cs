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
        var admin = app.MapGroup("/api/exams").RequireAuthorization(p => p.RequireRole("TenantAdmin"));
        admin.MapPost("/", async (CreateExam request, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 200 || request.ClosesAt <= request.OpensAt)
                return Results.BadRequest();
            var exam = new Exam { TenantId = tenant.TenantId, Id = Guid.NewGuid(), Title = request.Title.Trim(), OpensAt = request.OpensAt, ClosesAt = request.ClosesAt };
            await session.RunAsync(async db => { db.Exams.Add(exam); await db.SaveChangesAsync(ct); return true; }, ct);
            return Results.Created($"/api/exams/{exam.Id}", exam);
        });
        admin.MapPost("/{examId:guid}/questions", async (Guid examId, CreateQuestion request, TenantContext tenant, TenantDbSession session, RedisExamCache cache, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Prompt) || request.Prompt.Length > 2000) return Results.BadRequest();
            var question = await session.RunAsync(async db =>
            {
                if (!await db.Exams.AnyAsync(x => x.Id == examId, ct)) return null;
                var item = new Question { TenantId = tenant.TenantId, Id = Guid.NewGuid(), ExamId = examId, Prompt = request.Prompt.Trim() };
                db.Questions.Add(item); await db.SaveChangesAsync(ct); return item;
            }, ct);
            if (question is null) return Results.NotFound();
            await cache.InvalidateAsync(tenant.TenantId, examId);
            return Results.Created($"/api/exams/{examId}/questions/{question.Id}", question);
        });
        admin.MapPost("/{examId:guid}/attempts", async (Guid examId, CreateAttempt request, TenantContext tenant, TenantDbSession session, CancellationToken ct) =>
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
            return Results.Ok(new { result.attempt, result.exam, questions });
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

public sealed record CreateExam(string Title, DateTimeOffset OpensAt, DateTimeOffset ClosesAt);
public sealed record CreateQuestion(string Prompt);
public sealed record CreateAttempt(Guid StudentId);
public sealed record CreateStudentAccount(Guid StudentId, string Email, string Password);
public sealed record SubmitExam(Guid IdempotencyKey, JsonElement Answers);
public sealed record SaveAnswers(long Sequence, JsonElement Answers);
