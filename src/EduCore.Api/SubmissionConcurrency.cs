using System.Globalization;
using System.Threading.RateLimiting;
using EduCore.Infrastructure;

namespace EduCore.Api;

// Keeps one tenant from occupying every database connection while another tenant submits.
// The existing token bucket remains in front of this gate. Two levels: a per-tenant concurrency quota, then a
// shared ceiling sized below the DB pool, so a tenant burst can only ever take its own quota of the shared ceiling.
public sealed class SubmissionConcurrency(IConfiguration configuration) : IDisposable
{
    private readonly ConcurrencyLimiter _global = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = Math.Clamp(configuration.GetValue("SubmissionAdmission:GlobalPermitLimit", 56), 1, 1000),
        QueueLimit = 10000, QueueProcessingOrder = QueueProcessingOrder.OldestFirst
    });
    private readonly TimeSpan _queueTimeout = TimeSpan.FromMilliseconds(
        Math.Clamp(configuration.GetValue("SubmissionAdmission:QueueTimeoutMs", 3000), 50, 30000));
    private readonly PartitionedRateLimiter<HttpContext> _limiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
    {
        var tenant = http.RequestServices.GetRequiredService<TenantContext>();
        var profile = SelectProfile(configuration, tenant.Slug, DateTimeOffset.UtcNow);
        return RateLimitPartition.GetConcurrencyLimiter($"{tenant.TenantId}:{profile.Name}", _ =>
            new ConcurrencyLimiterOptions
            {
                PermitLimit = profile.Permits,
                QueueLimit = profile.Queue,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            });
    });

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var waitStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        // A queued request gives up after QueueTimeoutMs and gets 429 + Retry-After rather than hanging to a client timeout.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.HttpContext.RequestAborted);
        timeout.CancelAfter(_queueTimeout);
        RateLimitLease lease;
        try { lease = await _limiter.AcquireAsync(context.HttpContext, 1, timeout.Token); }
        catch (OperationCanceledException) when (!context.HttpContext.RequestAborted.IsCancellationRequested)
        {
            context.HttpContext.RequestServices.GetRequiredService<SubmissionMetrics>()
                .AdmissionWait(System.Diagnostics.Stopwatch.GetElapsedTime(waitStarted).TotalMilliseconds);
            context.HttpContext.Response.Headers.RetryAfter = "1";
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }
        using var _ = lease;
        RateLimitLease? globalLease = null;
        if (lease.IsAcquired)
        {
            try { globalLease = await _global.AcquireAsync(1, timeout.Token); }
            catch (OperationCanceledException) when (!context.HttpContext.RequestAborted.IsCancellationRequested) { }
        }
        using var __ = globalLease;
        context.HttpContext.RequestServices.GetRequiredService<SubmissionMetrics>()
            .AdmissionWait(System.Diagnostics.Stopwatch.GetElapsedTime(waitStarted).TotalMilliseconds);
        if (lease.IsAcquired && globalLease?.IsAcquired == true) return await next(context);
        context.HttpContext.Response.Headers.RetryAfter = "1";
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }

    private static (string Name, int Permits, int Queue) SelectProfile(IConfiguration config, string slug, DateTimeOffset now)
    {
        var tenant = config.GetSection($"SubmissionAdmission:Tenants:{slug}");
        var defaults = config.GetSection("SubmissionAdmission");
        var permits = tenant.GetValue<int?>("PermitLimit") ?? defaults.GetValue<int?>("DefaultPermitLimit") ?? 32;
        var queue = tenant.GetValue<int?>("QueueLimit") ?? defaults.GetValue<int?>("DefaultQueueLimit") ?? 400;
        var name = "default";
        foreach (var schedule in config.GetSection("SubmissionAdmission:Schedules").GetChildren())
        {
            if (!string.Equals(schedule["Tenant"], slug, StringComparison.OrdinalIgnoreCase) ||
                !DateTimeOffset.TryParse(schedule["StartsAtUtc"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start) ||
                !DateTimeOffset.TryParse(schedule["EndsAtUtc"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var end) ||
                now < start || now >= end) continue;
            permits = schedule.GetValue<int?>("PermitLimit") ?? permits;
            queue = schedule.GetValue<int?>("QueueLimit") ?? queue;
            name = schedule.Key;
            break;
        }
        if (permits < 1 || permits > 1000 || queue < 0 || queue > 10000)
            throw new InvalidOperationException("Submission admission limits are out of range");
        return (name, permits, queue);
    }

    public void Dispose() { _limiter.Dispose(); _global.Dispose(); }
}
