using System.Net.Http.Json;
using System.Text.Json;
using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace EduCore.Api;

public sealed record PlagiarismJob(Guid TenantId, Guid SubmissionId);

/// <summary>
/// Asynchronous plagiarism checks: main queue -> worker calls the external checker with a timeout; failures go to a
/// TTL retry queue that dead-letters back to the main queue; after MaxAttempts the job goes to the DLQ and the
/// submission is marked Failed. Submitting an assignment never depends on the checker or on the broker.
/// </summary>
public sealed class PlagiarismQueue(IConfiguration config, ILogger<PlagiarismQueue> logger) : IAsyncDisposable
{
    public const string Main = "educore.plagiarism";
    public const string Retry = "educore.plagiarism.retry";
    public const string Dead = "educore.plagiarism.dead";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;
    private IChannel? _channel;

    public static async Task DeclareAsync(IChannel channel, int retryDelayMs, CancellationToken ct = default)
    {
        await channel.QueueDeclareAsync(Dead, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
        await channel.QueueDeclareAsync(Main, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-dead-letter-exchange"] = "", ["x-dead-letter-routing-key"] = Dead }, cancellationToken: ct);
        await channel.QueueDeclareAsync(Retry, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-message-ttl"] = retryDelayMs, ["x-dead-letter-exchange"] = "", ["x-dead-letter-routing-key"] = Main }, cancellationToken: ct);
    }

    public async Task<bool> TryPublishAsync(Guid tenantId, Guid submissionId, string queue = Main)
    {
        if (string.IsNullOrWhiteSpace(config["RabbitMq:Uri"])) return false;
        try
        {
            await _gate.WaitAsync();
            try
            {
                if (_channel is not { IsOpen: true })
                {
                    if (_connection is not null) await _connection.DisposeAsync();
                    _connection = await SubmissionQueue.Factory(config).CreateConnectionAsync();
                    _channel = await _connection.CreateChannelAsync();
                    await DeclareAsync(_channel, RetryDelay(config));
                }
                var body = JsonSerializer.SerializeToUtf8Bytes(new PlagiarismJob(tenantId, submissionId));
                await _channel.BasicPublishAsync("", queue, mandatory: false, new BasicProperties { Persistent = true }, body);
                return true;
            }
            finally { _gate.Release(); }
        }
        catch (Exception ex)
        {
            // The submission is already committed as Pending; the worker sweeper re-queues it later.
            logger.LogWarning(ex, "Plagiarism job not queued; sweeper will retry");
            return false;
        }
    }

    public static int RetryDelay(IConfiguration config) => config.GetValue("Plagiarism:RetryDelayMs", 3000);

    public async ValueTask DisposeAsync()
    {
        if (_channel is not null) await _channel.DisposeAsync();
        if (_connection is not null) await _connection.DisposeAsync();
    }
}

public sealed class PlagiarismWorker(IServiceScopeFactory scopes, TenantCatalog catalog, IConfiguration config, IHttpClientFactory http,
    PlagiarismQueue queue, ILogger<PlagiarismWorker> logger) : BackgroundService
{
    private int MaxAttempts => config.GetValue("Plagiarism:MaxAttempts", 4);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _ = Task.Run(() => SweepLoop(stoppingToken), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await SubmissionQueue.Factory(config).CreateConnectionAsync(stoppingToken);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
                await PlagiarismQueue.DeclareAsync(channel, PlagiarismQueue.RetryDelay(config), stoppingToken);
                await channel.BasicQosAsync(0, 8, false, stoppingToken);
                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, delivery) =>
                {
                    try
                    {
                        var job = JsonSerializer.Deserialize<PlagiarismJob>(delivery.Body.Span);
                        if (job is not null && catalog.Find(job.TenantId) is { } tenant) await Process(job, tenant, stoppingToken);
                        await channel.BasicAckAsync(delivery.DeliveryTag, false);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Plagiarism job crashed; dead-lettering");
                        await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false);
                    }
                };
                await channel.BasicConsumeAsync(PlagiarismQueue.Main, autoAck: false, consumer, stoppingToken);
                await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Plagiarism worker unavailable");
                await Task.Delay(3000, stoppingToken);
            }
        }
    }

    private async Task Process(PlagiarismJob job, TenantDefinition tenant, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenant);
        var session = scope.ServiceProvider.GetRequiredService<TenantDbSession>();
        var content = await session.RunAsync<(string Content, int PlagiarismAttempts)?>(async db =>
        {
            var s = await db.AssignmentSubmissions.SingleOrDefaultAsync(x => x.Id == job.SubmissionId, ct);
            if (s is null || s.PlagiarismStatus is "Done" or "Failed") return null;
            s.PlagiarismStatus = "Checking"; s.PlagiarismAttempts += 1; s.CheckedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return (s.Content, s.PlagiarismAttempts);
        }, ct);
        if (content is null) return;
        decimal? similarity = null; string? error = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(config.GetValue("Plagiarism:TimeoutSeconds", 6)));
            var response = await http.CreateClient("plagiarism").PostAsJsonAsync(config["Plagiarism:Uri"], new { text = content.Value.Content }, timeout.Token);
            if (!response.IsSuccessStatusCode) error = $"HTTP {(int)response.StatusCode}";
            else similarity = (await response.Content.ReadFromJsonAsync<JsonElement>(timeout.Token)).GetProperty("similarity").GetDecimal();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { error = "timeout"; }
        catch (HttpRequestException ex) { error = ex.Message.Length > 150 ? ex.Message[..150] : ex.Message; }
        var final = similarity is not null || content.Value.PlagiarismAttempts >= MaxAttempts;
        await session.RunAsync(async db =>
        {
            var s = await db.AssignmentSubmissions.SingleAsync(x => x.Id == job.SubmissionId, ct);
            if (similarity is { } value) { s.PlagiarismStatus = "Done"; s.Similarity = Math.Clamp(Math.Round(value, 2), 0, 100); s.PlagiarismError = null; }
            else { s.PlagiarismStatus = final ? "Failed" : "Checking"; s.PlagiarismError = $"lần {s.PlagiarismAttempts}: {error}"; }
            s.CheckedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        if (similarity is null)
            await queue.TryPublishAsync(job.TenantId, job.SubmissionId, final ? PlagiarismQueue.Dead : PlagiarismQueue.Retry);
        logger.LogInformation("PLAGIARISM submission={Submission} attempt={Attempt} result={Result}", job.SubmissionId, content.Value.PlagiarismAttempts,
            similarity is not null ? $"done {similarity}" : final ? $"failed->dlq ({error})" : $"retry ({error})");
    }

    // Re-queues submissions whose job was never published (broker down at submit time) or whose worker died mid-check.
    private async Task SweepLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(config.GetValue("Plagiarism:SweepSeconds", 20)), ct);
                foreach (var slug in catalog.Slugs)
                {
                    if (catalog.Find(slug) is not { } tenant) continue;
                    using var scope = scopes.CreateScope();
                    scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenant);
                    var stale = DateTimeOffset.UtcNow.AddSeconds(-config.GetValue("Plagiarism:StaleSeconds", 60));
                    var ids = await scope.ServiceProvider.GetRequiredService<TenantDbSession>().RunAsync(db => db.AssignmentSubmissions.AsNoTracking()
                        .Where(s => (s.PlagiarismStatus == "Pending" || s.PlagiarismStatus == "Checking") && (s.CheckedAt ?? s.SubmittedAt) < stale && s.PlagiarismAttempts < MaxAttempts)
                        .Select(s => s.Id).Take(200).ToListAsync(ct), ct);
                    foreach (var id in ids) await queue.TryPublishAsync(tenant.Id, id);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "Plagiarism sweep failed"); }
        }
    }
}
