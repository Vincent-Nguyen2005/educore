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
