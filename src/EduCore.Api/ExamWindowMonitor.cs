using System.Collections.Concurrent;
using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EduCore.Api;

// Scheduled pre-scaling: exam close times are known in advance, so admission capacity for a tenant is raised
// while it has open attempts on exams that close within the configured window (default 10 minutes).
public sealed class ExamWindowMonitor(IServiceScopeFactory scopes, TenantCatalog catalog, IConfiguration config,
    PeakGate peak, ILogger<ExamWindowMonitor> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, int> _openAttemptsClosingSoon = new();

    public int OpenAttemptsClosingSoon(Guid tenantId) => _openAttemptsClosingSoon.GetValueOrDefault(tenantId);

    // Token bucket settings for the tenant right now. Base values apply outside the window.
    public (string Profile, int TokenLimit, int TokensPerSecond) Bucket(Guid tenantId)
    {
        var section = config.GetSection("SubmissionAdmission:TokenBucket");
        var baseLimit = section.GetValue("TokenLimit", 400);
        var baseRate = section.GetValue("TokensPerSecond", 200);
        var open = OpenAttemptsClosingSoon(tenantId);
        if (open <= 0) return ("base", baseLimit, baseRate);
        var pre = config.GetSection("SubmissionAdmission:PreScale");
        var max = pre.GetValue("MaxTokens", 20000);
        var limit = Math.Clamp((int)Math.Ceiling(open * pre.GetValue("TokensPerOpenAttempt", 1.1)), baseLimit, max);
        var rate = Math.Clamp((int)Math.Ceiling(open * pre.GetValue("RefillPerSecondPerOpenAttempt", 0.2)), baseRate, max);
        // Bucketed so a changing attempt count does not create a new limiter partition on every refresh.
        var step = Math.Max(1, pre.GetValue("ProfileStep", 500));
        limit = Math.Min(max, (limit + step - 1) / step * step);
        return ($"pre{limit}", limit, rate);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("SubmissionAdmission:PreScale:RefreshSeconds", 2), 1, 60));
        var window = TimeSpan.FromMinutes(Math.Clamp(config.GetValue("SubmissionAdmission:PreScale:WindowMinutes", 10), 1, 120));
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                var until = now + window;
                var closingNow = 0;
                foreach (var slug in catalog.Slugs)
                {
                    using var scope = scopes.CreateScope();
                    var definition = catalog.Find(slug)!;
                    scope.ServiceProvider.GetRequiredService<TenantContext>().Set(definition);
                    var count = await scope.ServiceProvider.GetRequiredService<TenantDbSession>().RunAsync(db =>
                        db.ExamAttempts.CountAsync(a => a.Status == "Open" && db.Exams.Any(e => e.Id == a.ExamId &&
                            e.OpensAt <= now && e.ClosesAt > now && e.ClosesAt <= until), stoppingToken), stoppingToken);
                    if (peak.Enabled)
                    {
                        // Peak deferral uses a shorter lead window: the end-of-exam rush happens in the last minutes.
                        var leadUntil = now + peak.Lead;
                        closingNow += await scope.ServiceProvider.GetRequiredService<TenantDbSession>().RunAsync(db =>
                            db.ExamAttempts.CountAsync(a => a.Status == "Open" && db.Exams.Any(e => e.Id == a.ExamId &&
                                e.OpensAt <= now && e.ClosesAt > now && e.ClosesAt <= leadUntil), stoppingToken), stoppingToken);
                    }
                    var previous = _openAttemptsClosingSoon.GetValueOrDefault(definition.Id);
                    _openAttemptsClosingSoon[definition.Id] = count;
                    if (count != previous) logger.LogInformation("PRESCALE tenant={Tenant} openAttemptsClosingSoon={Count}", slug, count);
                }
                peak.Update(closingNow);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Exam window refresh failed; keeping last values"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
