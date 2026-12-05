using System.Text.Json;
using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using StackExchange.Redis;

namespace EduCore.Api;

// C4 write-behind for autosave only (never for submit). Answers are stored in Redis under a key that always starts
// with the server-side tenant id taken from TenantContext, then flushed to PostgreSQL in batches. The final submit
// still commits to PostgreSQL before 202.
public sealed class AutosaveStore(IConfiguration config, ILogger<AutosaveStore> logger) : IAsyncDisposable
{
    private ConnectionMultiplexer? _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool Enabled => config.GetValue("Autosave:WriteBehind", true) && !string.IsNullOrWhiteSpace(config["Redis:Endpoint"]);

    public static string DraftKey(Guid tenantId, Guid studentId, Guid attemptId) => $"tenant:{tenantId}:student:{studentId}:attempt:{attemptId}";
    public static string MetaKey(Guid tenantId, Guid attemptId) => $"tenant:{tenantId}:attempt:{attemptId}:meta";
    public static string DirtyKey(Guid tenantId) => $"tenant:{tenantId}:autosave:dirty";

    // Compare-and-set: only a higher revision replaces the stored draft. Returns the stored revision.
    private const string SaveScript = """
        local current = tonumber(redis.call('HGET', KEYS[1], 'revision') or '0')
        local incoming = tonumber(ARGV[1])
        if incoming > current then
          redis.call('HSET', KEYS[1], 'revision', ARGV[1], 'answers', ARGV[2], 'savedAt', ARGV[3])
          redis.call('EXPIRE', KEYS[1], ARGV[4])
          redis.call('SADD', KEYS[2], ARGV[5])
          return {incoming, 1}
        end
        return {current, 0}
        """;

    public async Task<StackExchange.Redis.IDatabase?> DatabaseAsync()
    {
        var endpoint = config["Redis:Endpoint"];
        if (string.IsNullOrWhiteSpace(endpoint)) return null;
        if (_connection?.IsConnected == true) return _connection.GetDatabase();
        await _gate.WaitAsync();
        try
        {
            if (_connection?.IsConnected == true) return _connection.GetDatabase();
            _connection?.Dispose();
            _connection = await ConnectionMultiplexer.ConnectAsync(new ConfigurationOptions
            { EndPoints = { endpoint }, AbortOnConnectFail = false, ConnectTimeout = 1000, SyncTimeout = 1000 });
            return _connection.IsConnected ? _connection.GetDatabase() : null;
        }
        catch (RedisException ex) { logger.LogWarning(ex, "Redis unavailable; autosave uses PostgreSQL directly"); return null; }
        finally { _gate.Release(); }
    }

    public async Task<(long Revision, bool Applied)?> SaveAsync(Guid tenantId, Guid studentId, Guid attemptId, long revision, string answersJson)
    {
        try
        {
            var db = await DatabaseAsync();
            if (db is null) return null;
            var ttl = (int)TimeSpan.FromHours(config.GetValue("Autosave:DraftTtlHours", 6)).TotalSeconds;
            var result = (RedisResult[])(await db.ScriptEvaluateAsync(SaveScript,
                [DraftKey(tenantId, studentId, attemptId), DirtyKey(tenantId)],
                [revision, answersJson, DateTimeOffset.UtcNow.ToString("O"), ttl, $"{studentId}:{attemptId}"]))!;
            return ((long)result[0], (long)result[1] == 1);
        }
        catch (RedisException ex) { logger.LogWarning(ex, "Redis autosave failed; using PostgreSQL"); return null; }
    }

    public async Task<(long Revision, string Answers)?> GetAsync(Guid tenantId, Guid studentId, Guid attemptId)
    {
        try
        {
            var db = await DatabaseAsync();
            if (db is null) return null;
            var values = await db.HashGetAsync(DraftKey(tenantId, studentId, attemptId), ["revision", "answers"]);
            return values[0].IsNull || values[1].IsNull ? null : ((long)values[0], (string)values[1]!);
        }
        catch (RedisException) { return null; }
    }

    public record AttemptMeta(Guid StudentId, Guid ExamId, string Status, DateTimeOffset ClosesAt, Guid[] QuestionIds);

    public async Task<AttemptMeta?> GetMetaAsync(Guid tenantId, Guid attemptId)
    {
        try
        {
            var db = await DatabaseAsync();
            var value = db is null ? RedisValue.Null : await db.StringGetAsync(MetaKey(tenantId, attemptId));
            return value.IsNull ? null : JsonSerializer.Deserialize<AttemptMeta>((string)value!);
        }
        catch (RedisException) { return null; }
    }

    public async Task SetMetaAsync(Guid tenantId, Guid attemptId, AttemptMeta meta)
    {
        try
        {
            var db = await DatabaseAsync();
            if (db is not null) await db.StringSetAsync(MetaKey(tenantId, attemptId), JsonSerializer.Serialize(meta), TimeSpan.FromSeconds(30));
        }
        catch (RedisException) { }
    }

    public async Task InvalidateMetaAsync(Guid tenantId, Guid attemptId)
    {
        try { var db = await DatabaseAsync(); if (db is not null) await db.KeyDeleteAsync(MetaKey(tenantId, attemptId)); }
        catch (RedisException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null) await _connection.DisposeAsync();
        _gate.Dispose();
    }
}

// Flushes dirty drafts to PostgreSQL in batches, one tenant transaction at a time (RLS context per tenant).
public sealed class AutosaveFlusher(AutosaveStore store, TenantCatalog catalog, IServiceScopeFactory scopes, IConfiguration config,
    ILogger<AutosaveFlusher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = Math.Clamp(config.GetValue("Autosave:FlushBatch", 500), 1, 5000);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Clamp(config.GetValue("Autosave:FlushIntervalMs", 1000), 100, 60000)));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var slug in catalog.Slugs)
            {
                try { await FlushTenantAsync(catalog.Find(slug)!, batch, stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Autosave flush failed for {Tenant}; drafts stay in Redis", slug); }
            }
        }
    }

    public async Task<int> FlushTenantAsync(TenantDefinition tenant, int batch, CancellationToken ct)
    {
        var redis = await store.DatabaseAsync();
        if (redis is null) return 0;
        var members = await redis.SetPopAsync(AutosaveStore.DirtyKey(tenant.Id), batch);
        if (members.Length == 0) return 0;
        var attempts = new List<Guid>(); var students = new List<Guid>(); var revisions = new List<long>(); var answers = new List<string>();
        foreach (var member in members)
        {
            var parts = ((string)member!).Split(':');
            if (parts.Length != 2 || !Guid.TryParse(parts[0], out var studentId) || !Guid.TryParse(parts[1], out var attemptId)) continue;
            var draft = await store.GetAsync(tenant.Id, studentId, attemptId);
            if (draft is null) continue;
            attempts.Add(attemptId); students.Add(studentId); revisions.Add(draft.Value.Revision); answers.Add(draft.Value.Answers);
        }
        if (attempts.Count == 0) return 0;
        try
        {
            using var scope = scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenant);
            var updated = await scope.ServiceProvider.GetRequiredService<TenantDbSession>().RunAsync(async db =>
            {
                var connection = (NpgsqlConnection)db.Database.GetDbConnection();
                await using var command = new NpgsqlCommand("""
                    UPDATE public.exam_attempts a SET "AnswersJson" = d.answers, "AnswerRevision" = d.revision, "SavedAt" = now()
                    FROM unnest(@attempts, @students, @revisions, @answers) AS d(attempt, student, revision, answers)
                    WHERE a."TenantId" = public.current_tenant_id() AND a."Id" = d.attempt AND a."StudentId" = d.student
                      AND a."Status" = 'Open' AND a."AnswerRevision" < d.revision
                    """, connection, (NpgsqlTransaction?)db.Database.CurrentTransaction?.GetDbTransaction());
                command.Parameters.AddWithValue("attempts", NpgsqlDbType.Array | NpgsqlDbType.Uuid, attempts.ToArray());
                command.Parameters.AddWithValue("students", NpgsqlDbType.Array | NpgsqlDbType.Uuid, students.ToArray());
                command.Parameters.AddWithValue("revisions", NpgsqlDbType.Array | NpgsqlDbType.Bigint, revisions.ToArray());
                command.Parameters.AddWithValue("answers", NpgsqlDbType.Array | NpgsqlDbType.Jsonb, answers.ToArray());
                return await command.ExecuteNonQueryAsync(ct);
            }, ct);
            logger.LogInformation("AUTOSAVE_FLUSH tenant={Tenant} drafts={Drafts} updated={Updated}", tenant.Slug, attempts.Count, updated);
            return updated;
        }
        catch
        {
            // Put the drafts back so the next tick retries; the CAS on revision keeps the flush idempotent.
            await redis.SetAddAsync(AutosaveStore.DirtyKey(tenant.Id), members);
            throw;
        }
    }
}
