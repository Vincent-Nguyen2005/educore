using Microsoft.EntityFrameworkCore;

namespace EduCore.Infrastructure;

public sealed class TenantDbSession(EduCoreDbContext db, TenantContext tenant)
{
    public async Task<T> RunAsync<T>(Func<EduCoreDbContext, Task<T>> operation, CancellationToken cancellationToken)
    {
        if (tenant.TenantId == Guid.Empty) throw new UnauthorizedAccessException("Tenant is required");
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('app.tenant_id', {tenant.TenantId.ToString()}, true)", cancellationToken);
        var result = await operation(db);
        await tx.CommitAsync(cancellationToken);
        return result;
    }
}

/// <summary>
/// The submit hot path as one statement: the tenant context is set first (transaction-local, from the server-resolved
/// TenantContext, never from the request body), then public.submit_exam runs under FORCE RLS as educore_app.
/// Used by the per-request autocommit path and by SubmitBatcher, which puts several of these statements in one
/// transaction; each statement sets its own tenant before its function call, so the context can never leak between items.
/// </summary>
public static class TenantScopedSubmit
{
    public const string Sql =
        "WITH tenant_context AS MATERIALIZED (SELECT set_config('app.tenant_id', @tenant_text, true)) " +
        "SELECT public.submit_exam(@tenant,@attempt,@student,@user_id,@key,@answers) FROM tenant_context";

    public sealed record Item(Guid TenantId, Guid AttemptId, Guid StudentId, Guid UserId, Guid IdempotencyKey, string AnswersJson);

    public static void Bind(Npgsql.NpgsqlParameterCollection p, Item item)
    {
        if (item.TenantId == Guid.Empty) throw new UnauthorizedAccessException("Tenant is required");
        p.AddWithValue("tenant_text", NpgsqlTypes.NpgsqlDbType.Text, item.TenantId.ToString());
        p.AddWithValue("tenant", NpgsqlTypes.NpgsqlDbType.Uuid, item.TenantId);
        p.AddWithValue("attempt", NpgsqlTypes.NpgsqlDbType.Uuid, item.AttemptId);
        p.AddWithValue("student", NpgsqlTypes.NpgsqlDbType.Uuid, item.StudentId);
        p.AddWithValue("user_id", NpgsqlTypes.NpgsqlDbType.Uuid, item.UserId);
        p.AddWithValue("key", NpgsqlTypes.NpgsqlDbType.Uuid, item.IdempotencyKey);
        p.AddWithValue("answers", NpgsqlTypes.NpgsqlDbType.Jsonb, item.AnswersJson);
    }
}
