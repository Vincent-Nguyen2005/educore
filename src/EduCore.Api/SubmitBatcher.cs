using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using EduCore.Infrastructure;
using Npgsql;

namespace EduCore.Api;

/// <summary>
/// Group commit for the submit hot path (Submit:GroupCommit:Enabled). Submissions that arrive within WindowMs are
/// executed as one NpgsqlBatch inside one transaction: one round trip and one durable commit (synchronous_commit
/// stays on) for up to MaxBatch submissions. Every caller still gets its own submit_exam result, and only after the
/// COMMIT has returned, so a 202 is never sent for an uncommitted receipt. If the batch fails for any reason it is
/// rolled back and every item is retried on its own (submit_exam is idempotent per Idempotency-Key, so a retry after
/// an ambiguous commit returns the original receipt instead of a duplicate).
/// </summary>
public sealed class SubmitBatcher : BackgroundService
{
    private readonly Channel<Pending> _queue = Channel.CreateUnbounded<Pending>(new UnboundedChannelOptions { SingleWriter = false });
    private readonly NpgsqlDataSource? _dataSource;
    private readonly ILogger<SubmitBatcher> _logger;
    private readonly TimeSpan _window;
    private readonly int _maxBatch;
    private readonly int _executors;
    private long _batches, _items, _fallbacks, _maxSize;

    public bool Enabled { get; }

    private sealed record Pending(TenantScopedSubmit.Item Item, TaskCompletionSource<string> Result, long EnqueuedAt);

    public SubmitBatcher(IConfiguration config, ILogger<SubmitBatcher> logger)
    {
        _logger = logger;
        var section = config.GetSection("Submit:GroupCommit");
        Enabled = section.GetValue("Enabled", false) && !config.GetValue<bool>("WorkerOnly");
        _window = TimeSpan.FromMilliseconds(Math.Clamp(section.GetValue("WindowMs", 5.0), 0, 50));
        _maxBatch = Math.Clamp(section.GetValue("MaxBatch", 64), 1, 500);
        _executors = Math.Clamp(section.GetValue("Executors", 8), 1, 64);
        if (!Enabled) return;
        var builder = new NpgsqlConnectionStringBuilder(config.GetConnectionString("EduCore")
            ?? throw new InvalidOperationException("ConnectionStrings:EduCore is required"))
        { MaxPoolSize = _executors, MinPoolSize = 0 };
        _dataSource = NpgsqlDataSource.Create(builder.ConnectionString);
    }

    public Task<string> SubmitAsync(TenantScopedSubmit.Item item)
    {
        var pending = new Pending(item, new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously), Stopwatch.GetTimestamp());
        if (!_queue.Writer.TryWrite(pending)) throw new InvalidOperationException("Submit batcher is stopped");
        return pending.Result.Task;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Enabled) return Task.CompletedTask;
        _logger.LogInformation("GROUPCOMMIT enabled windowMs={Window} maxBatch={Max} executors={Executors}", _window.TotalMilliseconds, _maxBatch, _executors);
        var loops = Enumerable.Range(0, _executors).Select(_ => Task.Run(() => ExecutorLoop(stoppingToken), stoppingToken)).ToList();
        loops.Add(Task.Run(() => Report(stoppingToken), stoppingToken));
        return Task.WhenAll(loops);
    }

    private async Task ExecutorLoop(CancellationToken ct)
    {
        var reader = _queue.Reader;
        var batch = new List<Pending>(_maxBatch);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                batch.Clear();
                batch.Add(await reader.ReadAsync(ct));
                var deadline = Stopwatch.GetTimestamp() + (long)(_window.TotalSeconds * Stopwatch.Frequency);
                while (batch.Count < _maxBatch)
                {
                    if (reader.TryRead(out var next)) { batch.Add(next); continue; }
                    var remaining = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), deadline);
                    if (remaining <= TimeSpan.Zero) break;
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    wait.CancelAfter(remaining);
                    try { if (!await reader.WaitToReadAsync(wait.Token)) break; }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }
                }
                await ExecuteBatch(batch, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Submit batch executor failed");
                foreach (var p in batch) p.Result.TrySetException(ex);
            }
        }
        foreach (var p in batch) p.Result.TrySetCanceled();
    }

    private async Task ExecuteBatch(List<Pending> batch, CancellationToken ct)
    {
        var results = new string[batch.Count];
        try
        {
            await using var connection = await _dataSource!.OpenConnectionAsync(ct);
            await using (var tx = await connection.BeginTransactionAsync(ct))
            {
                await using var command = new NpgsqlBatch(connection, tx);
                foreach (var p in batch)
                {
                    var statement = new NpgsqlBatchCommand(TenantScopedSubmit.Sql);
                    TenantScopedSubmit.Bind(statement.Parameters, p.Item);
                    command.BatchCommands.Add(statement);
                }
                await using (var reader = await command.ExecuteReaderAsync(ct))
                {
                    for (var i = 0; i < batch.Count; i++)
                    {
                        if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("Missing submission result");
                        results[i] = reader.GetString(0);
                        await reader.NextResultAsync(ct);
                    }
                }
                await tx.CommitAsync(ct);
            }
            // Durable from here on: results are released only after COMMIT returned.
            Interlocked.Increment(ref _batches);
            Interlocked.Add(ref _items, batch.Count);
            long observed;
            while (batch.Count > (observed = Interlocked.Read(ref _maxSize)) && Interlocked.CompareExchange(ref _maxSize, batch.Count, observed) != observed) { }
            for (var i = 0; i < batch.Count; i++) batch[i].Result.TrySetResult(results[i]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Rolled back (or commit outcome unknown): retry each item alone. Idempotent per key, so no duplicates.
            _logger.LogWarning(ex, "Group commit of {Count} submissions failed; retrying one by one", batch.Count);
            Interlocked.Increment(ref _fallbacks);
            foreach (var p in batch)
            {
                try
                {
                    await using var connection = await _dataSource!.OpenConnectionAsync(ct);
                    await using var single = new NpgsqlCommand(TenantScopedSubmit.Sql, connection);
                    TenantScopedSubmit.Bind(single.Parameters, p.Item);
                    p.Result.TrySetResult((string)(await single.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Missing submission result")));
                }
                catch (Exception itemError) { p.Result.TrySetException(itemError); }
            }
        }
    }

    private async Task Report(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(ct))
        {
            var batches = Interlocked.Exchange(ref _batches, 0);
            var items = Interlocked.Exchange(ref _items, 0);
            var fallbacks = Interlocked.Exchange(ref _fallbacks, 0);
            var max = Interlocked.Exchange(ref _maxSize, 0);
            if (batches == 0 && fallbacks == 0) continue;
            _logger.LogInformation("GROUPCOMMIT_METRICS {Metrics}", JsonSerializer.Serialize(new
            {
                at = DateTimeOffset.UtcNow, batches, items, avgBatch = Math.Round((double)items / Math.Max(1, batches), 2), maxBatch = max, fallbacks
            }));
        }
    }

    public override void Dispose()
    {
        _queue.Writer.TryComplete();
        _dataSource?.Dispose();
        base.Dispose();
    }
}
