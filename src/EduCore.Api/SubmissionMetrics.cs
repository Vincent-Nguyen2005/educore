using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace EduCore.Api;

// Per-second structured metrics for the submit hot path. One JSON log line is written only for seconds with
// activity, so idle containers stay quiet. Prefix: SUBMIT_METRICS.
public sealed class SubmissionMetrics
{
    private long _inFlight;
    private long _maxInFlight;
    private long _started;
    private ConcurrentQueue<double> _admissionWait = new();
    private ConcurrentQueue<double> _dbOpen = new();
    private ConcurrentQueue<double> _transaction = new();
    private ConcurrentQueue<double> _server = new();
    private ConcurrentDictionary<int, long> _codes = new();

    public long InFlight => Interlocked.Read(ref _inFlight);

    public long Enter()
    {
        Interlocked.Increment(ref _started);
        var current = Interlocked.Increment(ref _inFlight);
        long observed;
        while (current > (observed = Interlocked.Read(ref _maxInFlight)) &&
               Interlocked.CompareExchange(ref _maxInFlight, current, observed) != observed) { }
        return Stopwatch.GetTimestamp();
    }

    public void Exit(long startedAt, int statusCode)
    {
        Interlocked.Decrement(ref _inFlight);
        _server.Enqueue(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
        _codes.AddOrUpdate(statusCode, 1, (_, v) => v + 1);
    }

    public void AdmissionWait(double ms) => _admissionWait.Enqueue(ms);
    public void DbOpen(double ms) => _dbOpen.Enqueue(ms);
    public void Transaction(double ms) => _transaction.Enqueue(ms);

    public object? Drain()
    {
        var started = Interlocked.Exchange(ref _started, 0);
        var server = Interlocked.Exchange(ref _server, new());
        if (started == 0 && server.IsEmpty && InFlight == 0) return null;
        var admission = Interlocked.Exchange(ref _admissionWait, new());
        var dbOpen = Interlocked.Exchange(ref _dbOpen, new());
        var tx = Interlocked.Exchange(ref _transaction, new());
        var codes = Interlocked.Exchange(ref _codes, new());
        var max = Interlocked.Exchange(ref _maxInFlight, InFlight);
        ThreadPool.GetAvailableThreads(out var availableWorkers, out _);
        ThreadPool.GetMaxThreads(out var maxWorkers, out _);
        return new
        {
            at = DateTimeOffset.UtcNow, started, inFlight = InFlight, maxInFlight = max,
            codes = codes.ToDictionary(x => x.Key.ToString(), x => x.Value),
            admissionWaitMs = Summary(admission), dbOpenMs = Summary(dbOpen), txMs = Summary(tx), serverMs = Summary(server),
            threadPool = new { threads = ThreadPool.ThreadCount, pending = ThreadPool.PendingWorkItemCount, busyWorkers = maxWorkers - availableWorkers },
            cpuMs = Math.Round(Process.GetCurrentProcess().TotalProcessorTime.TotalMilliseconds)
        };
    }

    private static object? Summary(ConcurrentQueue<double> queue)
    {
        if (queue.IsEmpty) return null;
        var values = queue.ToArray();
        Array.Sort(values);
        double At(double q) => Math.Round(values[Math.Max(0, (int)Math.Ceiling(values.Length * q) - 1)], 2);
        return new { n = values.Length, avg = Math.Round(values.Average(), 2), p50 = At(.5), p95 = At(.95), max = Math.Round(values[^1], 2) };
    }
}

public sealed class SubmissionMetricsReporter(SubmissionMetrics metrics, ILogger<SubmissionMetricsReporter> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var snapshot = metrics.Drain();
            if (snapshot is not null) logger.LogInformation("SUBMIT_METRICS {Metrics}", JsonSerializer.Serialize(snapshot));
        }
    }
}
