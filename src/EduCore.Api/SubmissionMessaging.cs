using System.Text.Json;
using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace EduCore.Api;

public sealed record SubmissionEvent(Guid TenantId, Guid ReceiptId);

internal static class SubmissionQueue
{
    public const string Main = "educore.submissions";
    public const string Dead = "educore.submissions.dead";
    public const string DeadExchange = "educore.submissions.dlx";

    public static ConnectionFactory Factory(IConfiguration config)
    {
        var uri = config["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is required");
        return new ConnectionFactory { Uri = new Uri(uri), AutomaticRecoveryEnabled = true };
    }

    public static async Task DeclareAsync(IChannel channel, CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(DeadExchange, ExchangeType.Direct, durable: true, cancellationToken: ct);
        await channel.QueueDeclareAsync(Dead, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "quorum" }, cancellationToken: ct);
        await channel.QueueBindAsync(Dead, DeadExchange, Dead, cancellationToken: ct);
        await channel.QueueDeclareAsync(Main, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum", ["x-delivery-limit"] = 5,
                ["x-dead-letter-exchange"] = DeadExchange, ["x-dead-letter-routing-key"] = Dead
            }, cancellationToken: ct);
    }
}

public sealed class OutboxPublisher(IServiceScopeFactory scopes, TenantCatalog catalog, IConfiguration config,
    PeakGate peak, ILogger<OutboxPublisher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await SubmissionQueue.Factory(config).CreateConnectionAsync(stoppingToken);
                var options = new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true);
                await using var channel = await connection.CreateChannelAsync(options, stoppingToken);
                await SubmissionQueue.DeclareAsync(channel, stoppingToken);
                var lastReport = DateTimeOffset.MinValue;
                var publishedSinceReport = 0;
                while (!stoppingToken.IsCancellationRequested)
                {
                    // Exam-close window: leave PostgreSQL to the submit path; rows stay durable in the outbox.
                    if (peak.ShouldDefer) { await Task.Delay(250, stoppingToken); continue; }
                    var published = 0;
                    foreach (var slug in catalog.Slugs)
                    {
                        using var scope = scopes.CreateScope();
                        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(catalog.Find(slug)!);
                        var session = scope.ServiceProvider.GetRequiredService<TenantDbSession>();
                        var pending = await session.RunAsync(db => db.SubmissionOutbox.AsNoTracking()
                            .Where(x => x.PublishedAt == null).OrderBy(x => x.CreatedAt).Take(50).ToListAsync(stoppingToken), stoppingToken);
                        foreach (var item in pending)
                        {
                            var body = JsonSerializer.SerializeToUtf8Bytes(new SubmissionEvent(item.TenantId, item.ReceiptId));
                            var properties = new BasicProperties { Persistent = true, ContentType = "application/json", MessageId = item.Id.ToString() };
                            await channel.BasicPublishAsync(exchange: "", routingKey: SubmissionQueue.Main,
                                mandatory: true, basicProperties: properties, body: body, cancellationToken: stoppingToken);
                            published++;
                        }
                        if (pending.Count > 0)
                        {
                            // Confirmed messages may be replayed after a crash before this update; the worker is idempotent.
                            var ids = pending.Select(x => x.Id).ToArray();
                            await session.RunAsync(async db =>
                            {
                                await db.SubmissionOutbox.Where(x => ids.Contains(x.Id) && x.PublishedAt == null)
                                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.PublishedAt, DateTimeOffset.UtcNow), stoppingToken);
                                return true;
                            }, stoppingToken);
                        }
                    }
                    publishedSinceReport += published;
                    if (DateTimeOffset.UtcNow - lastReport >= TimeSpan.FromSeconds(1))
                    {
                        // Queue depth of the outbox (durable, not yet published) and of RabbitMQ (published, not yet consumed).
                        var pendingTotal = 0;
                        foreach (var slug in catalog.Slugs)
                        {
                            using var scope = scopes.CreateScope();
                            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(catalog.Find(slug)!);
                            pendingTotal += await scope.ServiceProvider.GetRequiredService<TenantDbSession>().RunAsync(
                                db => db.SubmissionOutbox.CountAsync(x => x.PublishedAt == null, stoppingToken), stoppingToken);
                        }
                        var queueDepth = await channel.MessageCountAsync(SubmissionQueue.Main, stoppingToken);
                        if (pendingTotal > 0 || queueDepth > 0 || publishedSinceReport > 0)
                            logger.LogInformation("OUTBOX_METRICS {Metrics}", JsonSerializer.Serialize(new
                            {
                                at = DateTimeOffset.UtcNow, pending = pendingTotal, queueDepth, published = publishedSinceReport
                            }));
                        lastReport = DateTimeOffset.UtcNow;
                        publishedSinceReport = 0;
                    }
                    if (published == 0) await Task.Delay(500, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Outbox publisher unavailable; pending rows remain durable");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }
}

public sealed class SubmissionWorker(IServiceScopeFactory scopes, TenantCatalog catalog, IConfiguration config,
    IHostEnvironment environment, PeakGate peak, ILogger<SubmissionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await SubmissionQueue.Factory(config).CreateConnectionAsync(stoppingToken);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
                await SubmissionQueue.DeclareAsync(channel, stoppingToken);
                await channel.BasicQosAsync(0, 16, false, stoppingToken);
                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, delivery) =>
                {
                    try
                    {
                        // Exam-close window: the message stays unacked (not lost) until the window ends.
                        await peak.WaitAsync(stoppingToken);
                        var message = JsonSerializer.Deserialize<SubmissionEvent>(delivery.Body.Span);
                        if (message is null || message.ReceiptId == Guid.Empty)
                        {
                            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false);
                            return;
                        }
                        var definition = catalog.Find(message.TenantId);
                        if (definition is null)
                        {
                            // A worker that just started may not have loaded tenants provisioned at runtime yet. Refresh
                            // once; if the tenant is still unknown, requeue so x-delivery-limit decides on dead-lettering
                            // instead of rejecting a valid receipt straight to the DLQ.
                            await catalog.RefreshAsync(stoppingToken);
                            definition = catalog.Find(message.TenantId);
                            if (definition is null)
                            {
                                logger.LogWarning("Submission for unknown tenant {Tenant}; requeued", message.TenantId);
                                await Task.Delay(1000, stoppingToken);
                                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true);
                                return;
                            }
                        }
                        using var scope = scopes.CreateScope();
                        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(definition);
                        var session = scope.ServiceProvider.GetRequiredService<TenantDbSession>();
                        var found = await session.RunAsync(async db =>
                        {
                            var receipt = await db.SubmissionReceipts.SingleOrDefaultAsync(x => x.Id == message.ReceiptId);
                            if (receipt is null) return false;
                            var submission = await db.ExamSubmissions.SingleAsync(x => x.Id == receipt.SubmissionId);
                            if (submission.Status != "Processed")
                            {
                                submission.Status = "Processed";
                                receipt.Status = "Processed";
                                // Auto-grade multiple-choice questions in the same transaction that marks the receipt processed.
                                var examId = await db.ExamAttempts.Where(a => a.Id == submission.AttemptId).Select(a => a.ExamId).SingleAsync();
                                var key = await db.Questions.AsNoTracking().Where(q => q.ExamId == examId && q.CorrectAnswer != null)
                                    .Select(q => new { q.Id, q.CorrectAnswer, q.Points }).ToListAsync();
                                if (key.Count > 0)
                                {
                                    var given = JsonSerializer.Deserialize<Dictionary<Guid, string>>(submission.AnswersJson) ?? [];
                                    var (score, max) = EduCore.Domain.ExamGrader.Grade(given, key.Select(q => (q.Id, q.CorrectAnswer, q.Points)));
                                    submission.Score = score; submission.MaxScore = max;
                                }
                                var plugins = await db.TenantPlugins.AsNoTracking()
                                    .Where(x => x.State == "Enabled" && db.PluginCatalog.Any(c =>
                                        c.Id == x.PluginId && c.Approved && c.EndpointKey == "notification" && c.ExtensionPoint == "submission.accepted"))
                                    .Select(x => x.PluginId).ToListAsync();
                                foreach (var pluginId in plugins)
                                    db.PluginDeliveries.Add(new EduCore.Domain.PluginDelivery
                                    {
                                        TenantId = message.TenantId, Id = Guid.NewGuid(), ReceiptId = receipt.Id,
                                        PluginId = pluginId
                                    });
                                await db.SaveChangesAsync();
                                CrashAtCheckpoint(message.ReceiptId, "BeforeCommit");
                            }
                            return true;
                        }, CancellationToken.None);
                        if (found) CrashAtCheckpoint(message.ReceiptId, "AfterCommitBeforeAck");
                        if (found) await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
                        else await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Submission processing failed; broker will retry or dead-letter");
                        await Task.Delay(1000);
                        await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true);
                    }
                };
                await channel.BasicConsumeAsync(SubmissionQueue.Main, autoAck: false, consumer, stoppingToken);
                await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Submission worker unavailable");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }

    private void CrashAtCheckpoint(Guid receiptId, string stage)
    {
        if (!environment.IsEnvironment("FaultTest") || !config.GetValue<bool>("FaultInjection:Enabled") ||
            !Guid.TryParse(config["FaultInjection:ReceiptId"], out var selected) || selected != receiptId ||
            config["FaultInjection:Stage"] != stage) return;
        var marker = $"FAULT_INJECTION checkpoint={stage} receipt={receiptId}";
        Console.Error.WriteLine(marker);
        Console.Error.Flush();
        Environment.FailFast(marker);
    }
}
