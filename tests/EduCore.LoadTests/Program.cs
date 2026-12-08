using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EduCore.Api;
using EduCore.Domain;
using Microsoft.Extensions.Configuration;
using Npgsql;

if (args.Length > 0 && args[0] == "idle-connections") { Environment.Exit(await BackgroundLoad.IdleConnectionsAsync(args[1..])); }
if (args.Length > 0 && args[0] == "background") { Environment.Exit(await BackgroundLoad.RunAsync(args[1..])); }
if (args.Length > 0 && args[0] == "reliability") { Environment.Exit(await ReliabilityTest.RunAsync(args[1..])); }
if ((args.Length != 2 && args.Length != 3) || !int.TryParse(args[0], out var count) || !int.TryParse(args[1], out var seconds)
    || count < 1 || count > 8000 || seconds < 1 || seconds > 120)
    throw new ArgumentException("Usage: EduCore.LoadTests <count 1..8000> <duration seconds 1..120> [tenant slug, default loadtest]");
// Load runs default to the isolated `loadtest` tenant so the demo tenants a/b keep clean data (scripts/reset-demo-data.ps1).
var tenantSlug = args.Length == 3 ? args[2] : "loadtest";
if (!System.Text.RegularExpressions.Regex.IsMatch(tenantSlug, "^[a-z][a-z0-9-]{0,30}$")) throw new ArgumentException("Invalid tenant slug");
var dbPassword = Environment.GetEnvironmentVariable("EDUCORE_LOAD_DB_PASSWORD")
    ?? throw new InvalidOperationException("EDUCORE_LOAD_DB_PASSWORD is required");
var jwtKey = Environment.GetEnvironmentVariable("EDUCORE_LOAD_JWT_KEY")
    ?? throw new InvalidOperationException("EDUCORE_LOAD_JWT_KEY is required");
var dbBuilder = new NpgsqlConnectionStringBuilder
{
    Host = "127.0.0.1", Port = 5434, Database = "educore_net", Username = "postgres", Password = dbPassword
};
await using var db = new NpgsqlConnection(dbBuilder.ConnectionString);
await db.OpenAsync();
Guid tenantId;
await using (var lookupTenant = new NpgsqlCommand("SELECT \"Id\" FROM public.tenant_registry WHERE \"Slug\" = @s AND \"State\" = 'Active'", db))
{
    lookupTenant.Parameters.AddWithValue("s", tenantSlug);
    tenantId = await lookupTenant.ExecuteScalarAsync() is Guid found ? found : throw new ArgumentException($"Tenant {tenantSlug} is not active; run scripts/reset-demo-data.ps1");
}
var tenantText = tenantId.ToString();
var examId = Guid.NewGuid();
var questionId = Guid.NewGuid();
var run = Guid.NewGuid().ToString("N")[..12];
var prefix = $"load-{run}-";
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Jwt:Key"] = jwtKey, ["Jwt:Issuer"] = "EduCore.Local", ["Jwt:Audience"] = "EduCore.Frontend"
}).Build();
var tokens = new TokenService(config);
var safeToClean = true;
var resultsFolder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "results"));
Directory.CreateDirectory(resultsFolder);
var startedAtUtc = DateTimeOffset.UtcNow;
var startedCount = 0;
var completedCount = 0;
var acknowledgedCount = 0;
var errorCount = 0;

// Progress and the final verdict go to public.load_test_runs (FORCE RLS), shared by every API replica. Written as the
// unprivileged educore_app role with app.tenant_id set to the run's tenant (resolved from tenant_registry above).
var appDbPassword = Environment.GetEnvironmentVariable("EDUCORE_LOAD_APP_DB_PASSWORD")
    ?? throw new InvalidOperationException("EDUCORE_LOAD_APP_DB_PASSWORD is required");
var appDb = new NpgsqlConnectionStringBuilder
{
    Host = "127.0.0.1", Port = 5434, Database = "educore_net", Username = "educore_app", Password = appDbPassword, MaxPoolSize = 2
}.ConnectionString;
var progressGate = new SemaphoreSlim(1, 1);
async Task WriteProgress(object snapshot)
{
    var node = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(snapshot))!.AsObject();
    var status = (string)node["status"]!;
    bool? passedValue = node["passed"] is { } p ? (bool)p : null;
    await progressGate.WaitAsync();
    try
    {
        await using var connection = new NpgsqlConnection(appDb);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await using (var context = new NpgsqlCommand("SELECT set_config('app.tenant_id', @t, true)", connection, tx))
        {
            context.Parameters.AddWithValue("t", tenantText);
            await context.ExecuteNonQueryAsync();
        }
        await using (var upsert = new NpgsqlCommand("""
            INSERT INTO public.load_test_runs (tenant_id, run_id, status, count, seconds, passed, snapshot, started_at, updated_at)
            VALUES (@t, @run, @status, @count, @seconds, @passed, @snapshot, @started, now())
            ON CONFLICT (tenant_id, run_id) DO UPDATE SET status = EXCLUDED.status, passed = EXCLUDED.passed,
              snapshot = EXCLUDED.snapshot, updated_at = now()
            """, connection, tx))
        {
            upsert.Parameters.AddWithValue("t", tenantId);
            upsert.Parameters.AddWithValue("run", run);
            upsert.Parameters.AddWithValue("status", status);
            upsert.Parameters.AddWithValue("count", count);
            upsert.Parameters.AddWithValue("seconds", seconds);
            upsert.Parameters.AddWithValue("passed", (object?)passedValue ?? DBNull.Value);
            upsert.Parameters.AddWithValue("snapshot", NpgsqlTypes.NpgsqlDbType.Jsonb, node.ToJsonString());
            upsert.Parameters.AddWithValue("started", startedAtUtc);
            await upsert.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }
    catch (Exception ex) when (status == "running" && ex is NpgsqlException or TimeoutException)
    {
        Console.Error.WriteLine($"progress write skipped: {ex.Message}"); // a missed tick must not abort the measurement
    }
    finally { progressGate.Release(); }
}

async Task Execute(string sql, params (string Name, object Value)[] values)
{
    await using var cmd = new NpgsqlCommand(sql, db);
    foreach (var (name, value) in values) cmd.Parameters.AddWithValue(name, value);
    await cmd.ExecuteNonQueryAsync();
}

try
{
    await WriteProgress(new { run, tenant = tenantSlug, count, seconds, status = "preparing", startedAtUtc,
        started = 0, completed = 0, acknowledged = 0, errors = 0, elapsedSeconds = 0.0 });
    await Execute("INSERT INTO public.exams (\"TenantId\",\"Id\",\"Title\",\"OpensAt\",\"ClosesAt\") VALUES (@t,@e,@title,now()-interval '1 minute',now()+@closes)",
        ("t", tenantId), ("e", examId), ("title", $"Load {run}"),
        // A short burst models the end-of-exam rush: the exam closes 150 s after seeding, inside the 10-minute pre-scaling
        // window and inside the 180 s peak-deferral lead window (the burst itself ends long before the close).
        ("closes", seconds <= 10 ? TimeSpan.FromSeconds(150) : TimeSpan.FromMinutes(30)));
    await Execute("INSERT INTO public.questions (\"TenantId\",\"Id\",\"ExamId\",\"Prompt\") VALUES (@t,@q,@e,'Load question')",
        ("t", tenantId), ("q", questionId), ("e", examId));
    await Execute("INSERT INTO public.students (\"TenantId\",\"Id\",\"StudentNumber\",\"FullName\") SELECT @t,gen_random_uuid(),@p || n,'Load Student' FROM generate_series(1,@n) n",
        ("t", tenantId), ("p", prefix), ("n", count));
    await Execute("INSERT INTO public.exam_attempts (\"TenantId\",\"Id\",\"ExamId\",\"StudentId\",\"Status\") SELECT @t,gen_random_uuid(),@e,\"Id\",'Open' FROM public.students WHERE \"TenantId\"=@t AND \"StudentNumber\" LIKE @p",
        ("t", tenantId), ("e", examId), ("p", prefix + "%"));
    await Execute("INSERT INTO public.app_users (\"TenantId\",\"Id\",\"Email\",\"PasswordHash\",\"Role\",\"Active\",\"StudentId\") SELECT @t,gen_random_uuid(),'load-' || \"Id\" || '@example.test','load-test-disabled','Student',true,\"Id\" FROM public.students WHERE \"TenantId\"=@t AND \"StudentNumber\" LIKE @p",
        ("t", tenantId), ("p", prefix + "%"));

    var targets = new List<(Guid Attempt, string Token)>();
    await using (var cmd = new NpgsqlCommand("SELECT a.\"Id\",a.\"StudentId\",u.\"Id\" FROM public.exam_attempts a JOIN public.app_users u ON (a.\"TenantId\",a.\"StudentId\")=(u.\"TenantId\",u.\"StudentId\") WHERE a.\"TenantId\"=@t AND a.\"ExamId\"=@e", db))
    {
        cmd.Parameters.AddWithValue("t", tenantId);
        cmd.Parameters.AddWithValue("e", examId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var studentId = reader.GetGuid(1);
            var user = new AppUser { TenantId = tenantId, Id = reader.GetGuid(2), StudentId = studentId,
                Email = $"load-{studentId}@example.test", PasswordHash = "load-test-disabled", Role = "Student" };
            targets.Add((reader.GetGuid(0), tokens.Create(user)));
        }
    }
    if (targets.Count != count) throw new Exception($"Seeded {targets.Count} attempts, expected {count}");
    // Open-loop arrivals: every simulated student is an independent browser, so request i is dispatched at its scheduled
    // time (seconds * i / count) no matter how many earlier requests are still waiting for a response. There is no client
    // concurrency cap that could delay a start, and latency is measured from the dispatch time, so any client-side delay
    // counts against the server (no coordinated omission). EDUCORE_LOAD_BASE_URLS (comma separated) spreads requests
    // round-robin over several API instances, as an external load balancer would.
    var maxConcurrent = count;
    ThreadPool.GetMinThreads(out var minWorkers, out var minIo);
    ThreadPool.SetMinThreads(Math.Max(minWorkers, 256), Math.Max(minIo, 256));
    var baseUrls = (Environment.GetEnvironmentVariable("EDUCORE_LOAD_BASE_URLS") ?? Environment.GetEnvironmentVariable("EDUCORE_LOAD_BASE_URL") ?? "http://127.0.0.1:8082")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    var clients = baseUrls.Select(url => new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = count, PooledConnectionLifetime = TimeSpan.FromMinutes(2), ConnectTimeout = TimeSpan.FromSeconds(10) })
        { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(30) }).ToArray();
    HttpClient ClientFor(int index) => clients[index % clients.Length];
    var json = JsonSerializer.Serialize(new Dictionary<string, string> { [questionId.ToString()] = "4" });
    var latency = new double[count];
    var codes = new int[count];
    var receiptIds = new Guid[count];
    var sentAt = new double[count];
    var dueAt = new double[count];
    var completedAt = new double[count];
    var keys = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();
    safeToClean = false;
    // Attempts exist before the rush, as in a real exam; give the server's exam-window refresh time to see them.
    var openWait = int.TryParse(Environment.GetEnvironmentVariable("EDUCORE_LOAD_OPEN_WAIT_SECONDS"), out var w) ? w : (seconds <= 10 ? 5 : 0);
    if (openWait > 0) await Task.Delay(TimeSpan.FromSeconds(openWait));
    var scheduledStart = Environment.GetEnvironmentVariable("EDUCORE_LOAD_START_AT_UTC");
    if (!string.IsNullOrWhiteSpace(scheduledStart))
    {
        var startsAt = DateTimeOffset.Parse(scheduledStart, System.Globalization.CultureInfo.InvariantCulture);
        var remaining = startsAt - DateTimeOffset.UtcNow;
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
    }
    // CPU time used by containers during the burst (cgroup v2 cpu.stat usage_usec), read just before the first request
    // and right after the last response. Best effort: null if docker is not reachable.
    var cpuContainers = (Environment.GetEnvironmentVariable("EDUCORE_LOAD_CPU_CONTAINERS") ?? "educore-net-db-1").Split(',', StringSplitOptions.RemoveEmptyEntries);
    static long? CpuUsec(string container)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("docker", $"exec {container} cat /sys/fs/cgroup/cpu.stat") { RedirectStandardOutput = true, UseShellExecute = false })!;
            var text = p.StandardOutput.ReadToEnd(); p.WaitForExit(5000);
            var line = text.Split('\n').FirstOrDefault(l => l.StartsWith("usage_usec "));
            return line is null ? null : long.Parse(line[11..].Trim());
        }
        catch { return null; }
    }
    var cpuBefore = cpuContainers.ToDictionary(c => c, CpuUsec);
    // Timer resolution and GC mode are set before the clock starts: starting a no-GC region runs a collection first.
    using var timerResolution = DispatchTiming.HighResolutionTimer();
    var timeCritical = false;
    var gcBefore = (G0: GC.CollectionCount(0), G1: GC.CollectionCount(1), G2: GC.CollectionCount(2), Pause: GC.GetTotalPauseDuration());
    var quietGc = DispatchTiming.QuietGc();
    var watch = Stopwatch.StartNew();
    using var progressTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
    var progressTask = Task.Run(async () =>
    {
        while (await progressTimer.WaitForNextTickAsync())
            await WriteProgress(new { run, tenant = tenantSlug, count, seconds, status = "running", startedAtUtc,
                started = Volatile.Read(ref startedCount), completed = Volatile.Read(ref completedCount),
                acknowledged = Volatile.Read(ref acknowledgedCount), errors = Volatile.Read(ref errorCount),
                elapsedSeconds = Math.Round(watch.Elapsed.TotalSeconds, 2) });
    });
    var instances = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
    async Task Send(int index)
    {
        var target = targets[index];
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/exam-attempts/{target.Attempt}/submit");
            request.Headers.Add("X-Tenant-Slug", tenantSlug);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.Token);
            request.Headers.Add("Idempotency-Key", keys[index].ToString());
            request.Content = new StringContent($"{{\"idempotencyKey\":\"{keys[index]}\",\"answers\":{json}}}", Encoding.UTF8, "application/json");
            using var response = await ClientFor(index).SendAsync(request);
            codes[index] = (int)response.StatusCode;
            if (response.Headers.TryGetValues("X-EduCore-Instance", out var instance)) instances.AddOrUpdate(instance.First(), 1, (_, n) => n + 1);
            if (codes[index] == 202)
            {
                using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                receiptIds[index] = payload.RootElement.GetProperty("id").GetGuid();
            }
        }
        catch (TaskCanceledException) { codes[index] = -1; }
        catch (HttpRequestException) { codes[index] = 0; }
        completedAt[index] = watch.Elapsed.TotalSeconds;
        latency[index] = (completedAt[index] - sentAt[index]) * 1000;
        if (codes[index] == 202) Interlocked.Increment(ref acknowledgedCount);
        else Interlocked.Increment(ref errorCount);
        Interlocked.Increment(ref completedCount);
    }
    var tasks = new Task[count];
    // Dedicated dispatcher thread (DispatchTiming): 1 ms system timer, TIME_CRITICAL priority, no GC pause during the
    // burst; it sleeps while the next due time is more than 3 ms away and spins for the last 3 ms. sentAt is read from
    // the stopwatch at the real send, after the wait; the schedule (seconds * index / count) is unchanged.
    var dispatcher = new Thread(() =>
    {
        timeCritical = DispatchTiming.MakeCurrentThreadTimeCritical();
        for (var index = 0; index < count; index++)
        {
            var due = (double)seconds * index / count;
            dueAt[index] = due;
            DispatchTiming.WaitUntil(watch, due, 0.003);
            sentAt[index] = watch.Elapsed.TotalSeconds;
            Interlocked.Increment(ref startedCount);
            var captured = index;
            tasks[index] = Task.Run(() => Send(captured));
        }
    }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "load-dispatcher" };
    dispatcher.Start();
    dispatcher.Join();
    var dispatchEndedAt = watch.Elapsed.TotalSeconds;
    var noGcHeld = quietGc.Mode != "NoGCRegion" || System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion;
    quietGc.Scope.Dispose();
    var gcDuringDispatch = new
    {
        mode = quietGc.Mode, noGcRegionMb = quietGc.NoGcBytes / 1024 / 1024, noGcRegionHeldUntilLastSend = noGcHeld,
        gen0 = GC.CollectionCount(0) - gcBefore.G0, gen1 = GC.CollectionCount(1) - gcBefore.G1, gen2 = GC.CollectionCount(2) - gcBefore.G2,
        pauseMs = Math.Round((GC.GetTotalPauseDuration() - gcBefore.Pause).TotalMilliseconds, 3)
    };
    await Task.WhenAll(tasks);
    var burstSeconds = watch.Elapsed.TotalSeconds;
    var cpuAfter = cpuContainers.ToDictionary(c => c, CpuUsec);
    var burstCpu = cpuContainers.ToDictionary(c => c, c => cpuBefore[c] is long b && cpuAfter[c] is long a
        ? new { cpuSeconds = Math.Round((a - b) / 1e6, 2), meanCores = Math.Round((a - b) / 1e6 / burstSeconds, 2) } : null);
    progressTimer.Dispose();
    await progressTask;
    var elapsed = watch.Elapsed.TotalSeconds;
    var ack = codes.Count(x => x == (int)HttpStatusCode.Accepted);
    var errors = codes.Length - ack;
    var acceptedLatencies = latency.Where((_, i) => codes[i] == 202).OrderBy(x => x).ToArray();
    var processed = 0L;
    var drainWatch = Stopwatch.StartNew();
    while (drainWatch.Elapsed < TimeSpan.FromMinutes(5))
    {
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM public.submission_receipts r JOIN public.exam_submissions s ON (r.\"TenantId\",r.\"SubmissionId\")=(s.\"TenantId\",s.\"Id\") WHERE s.\"TenantId\"=@t AND s.\"AttemptId\" IN (SELECT \"Id\" FROM public.exam_attempts WHERE \"TenantId\"=@t AND \"ExamId\"=@e) AND r.\"Status\"='Processed'", db);
        cmd.Parameters.AddWithValue("t", tenantId); cmd.Parameters.AddWithValue("e", examId);
        processed = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        if (processed >= ack) break;
        await Task.Delay(1000);
    }
    long persisted;
    long distinctAttempts;
    await using (var cmd = new NpgsqlCommand("SELECT count(*), count(DISTINCT \"AttemptId\") FROM public.exam_submissions WHERE \"TenantId\"=@t AND \"AttemptId\" IN (SELECT \"Id\" FROM public.exam_attempts WHERE \"TenantId\"=@t AND \"ExamId\"=@e)", db))
    {
        cmd.Parameters.AddWithValue("t", tenantId); cmd.Parameters.AddWithValue("e", examId);
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        persisted = reader.GetInt64(0); distinctAttempts = reader.GetInt64(1);
    }
    var storedReceipts = new HashSet<Guid>();
    await using (var cmd = new NpgsqlCommand("SELECT r.\"Id\" FROM public.submission_receipts r JOIN public.exam_submissions s ON (r.\"TenantId\",r.\"SubmissionId\")=(s.\"TenantId\",s.\"Id\") JOIN public.exam_attempts a ON (s.\"TenantId\",s.\"AttemptId\")=(a.\"TenantId\",a.\"Id\") WHERE a.\"TenantId\"=@t AND a.\"ExamId\"=@e", db))
    {
        cmd.Parameters.AddWithValue("t", tenantId); cmd.Parameters.AddWithValue("e", examId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) storedReceipts.Add(reader.GetGuid(0));
    }
    // C5 ambiguous ACK: every request without a 202 is looked up again by its Idempotency-Key.
    var resolvedByKey = 0;
    var lookupFailures = 0;
    foreach (var index in Enumerable.Range(0, count).Where(i => codes[i] != 202))
    {
        using var lookup = new HttpRequestMessage(HttpMethod.Get, $"/api/receipts/by-key/{keys[index]}");
        lookup.Headers.Add("X-Tenant-Slug", tenantSlug);
        lookup.Headers.Authorization = new AuthenticationHeaderValue("Bearer", targets[index].Token);
        try
        {
            using var found = await ClientFor(index).SendAsync(lookup);
            if (found.StatusCode == HttpStatusCode.OK)
            {
                using var payload = JsonDocument.Parse(await found.Content.ReadAsStringAsync());
                receiptIds[index] = payload.RootElement.GetProperty("id").GetGuid();
                resolvedByKey++;
            }
            else if (found.StatusCode != HttpStatusCode.NotFound) lookupFailures++;
        }
        catch (HttpRequestException) { lookupFailures++; }
    }
    var acknowledgedReceipts = receiptIds.Where(x => x != Guid.Empty).ToHashSet();
    var clientAckReceipts = receiptIds.Where((x, i) => codes[i] == 202 && x != Guid.Empty).ToHashSet();
    var missingAcknowledgedIds = clientAckReceipts.Except(storedReceipts).Count();
    var persistedWithoutClientAck = storedReceipts.Except(clientAckReceipts).Count();
    var persistedNotTraceableByKey = storedReceipts.Except(acknowledgedReceipts).Count();
    safeToClean = processed >= ack && persisted == acknowledgedReceipts.Count && missingAcknowledgedIds == 0 && persistedNotTraceableByKey == 0;
    var result = new
    {
        run, tenant = tenantSlug, count, seconds, maxConcurrent, elapsedSeconds = Math.Round(elapsed, 2), acknowledged = ack, errors,
        generated = sentAt.Count(x => x > 0), timeouts = codes.Count(x => x == -1),
        droppedFromArrivalWindow = sentAt.Count(x => x > seconds),
        lastAcknowledgedAtSeconds = Math.Round(completedAt.Where((_, i) => codes[i] == 202).DefaultIfEmpty(0).Max(), 2),
        statusCodes = codes.GroupBy(x => x).ToDictionary(g => g.Key.ToString(), g => g.Count()),
        requestsStartedWithinSchedule = sentAt.Count(x => x <= seconds),
        acknowledgedWithinSchedule = completedAt.Where((_, i) => codes[i] == 202).Count(x => x <= seconds),
        requestsStartedWithin60Seconds = sentAt.Count(x => x <= 60),
        acknowledgedWithin60Seconds = completedAt.Where((_, i) => codes[i] == 202).Count(x => x <= 60),
        p50Ms = acceptedLatencies.Length == 0 ? (double?)null : Math.Round(acceptedLatencies[(int)Math.Ceiling(ack * .50) - 1], 2),
        p95Ms = acceptedLatencies.Length == 0 ? (double?)null : Math.Round(acceptedLatencies[(int)Math.Ceiling(ack * .95) - 1], 2),
        p99Ms = acceptedLatencies.Length == 0 ? (double?)null : Math.Round(acceptedLatencies[(int)Math.Ceiling(ack * .99) - 1], 2),
        throughputPerSecond = Math.Round(ack / elapsed, 2), processed, persisted,
        duplicates = persisted - distinctAttempts, drainSeconds = Math.Round(drainWatch.Elapsed.TotalSeconds, 2),
        lostAcknowledged = missingAcknowledgedIds, persistedWithoutClientAck, resolvedByKey, lookupFailures, persistedNotTraceableByKey,
        acknowledgedReceiptIdsMatched = clientAckReceipts.Count - missingAcknowledgedIds,
        // Distinct API processes that answered (X-EduCore-Instance), not the number of base URLs: behind a load
        // balancer one URL can reach several replicas.
        apiInstances = instances.Count, requestsPerApiInstance = instances.Values.OrderByDescending(x => x).ToArray(), baseUrls = clients.Length,
        dispatchLagMsP99 = Math.Round(sentAt.Zip(dueAt, (s, d) => (s - d) * 1000).OrderBy(x => x).ElementAt(Math.Max(0, (int)Math.Ceiling(count * .99) - 1)), 3),
        dispatchLagMsMax = Math.Round(sentAt.Zip(dueAt, (s, d) => (s - d) * 1000).Max(), 3),
        dispatchLagMsLast = Math.Round((sentAt[count - 1] - dueAt[count - 1]) * 1000, 3),
        dispatchLagOver05Ms = sentAt.Zip(dueAt, (s, d) => (s - d) * 1000).Count(x => x > 0.5),
        dispatchLagMaxAtSeconds = Math.Round(dueAt[Array.IndexOf(sentAt.Zip(dueAt, (s, d) => s - d).ToArray(), sentAt.Zip(dueAt, (s, d) => s - d).Max())], 3),
        dispatcher = new { timerResolutionMs = OperatingSystem.IsWindows() ? 1 : (int?)null, spinWindowMs = 3, timeCritical, endedAtSeconds = Math.Round(dispatchEndedAt, 4), gc = gcDuringDispatch },
        latencyMeasuredFrom = "dispatch",
        burstSeconds = Math.Round(burstSeconds, 2), burstCpu
    };
    // ADR-009: PASS = every request started inside the schedule window, every one acknowledged (HTTP 202), p95 of the
    // ACK latency < 1 s, nothing lost or duplicated. "ACK inside the window" stays a secondary metric only: the last
    // request starts at (count-1)/count * seconds and needs a processing time > 0, so it cannot reach 100 % by design.
    var passed = result.requestsStartedWithinSchedule == count && result.acknowledged == count && result.p95Ms is < 1000
        && result.lostAcknowledged == 0 && result.duplicates == 0;
    var verdict = new
    {
        criterion = "ADR-009: requestsStartedWithinSchedule = count, acknowledged = count, p95 < 1000 ms, lostAcknowledged = 0, duplicates = 0",
        passed,
        secondary = new { name = "acknowledgedWithinSchedule", value = result.acknowledgedWithinSchedule, of = count,
            passedOldCriterion = result.acknowledgedWithinSchedule == count && result.p95Ms is < 1000 && result.lostAcknowledged == 0 && result.duplicates == 0 }
    };
    var node = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(result))!.AsObject();
    node["verdict"] = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(verdict));
    var output = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    Console.WriteLine(output);
    await File.WriteAllTextAsync(Path.Combine(resultsFolder, $"qa01-dotnet-{count}-{seconds}-{run}.json"), output);
    await WriteProgress(new { run, tenant = tenantSlug, count, seconds, status = "complete", startedAtUtc,
        started = startedCount, completed = completedCount, acknowledged = ack, errors, elapsedSeconds = Math.Round(elapsed, 2),
        result.acknowledgedWithinSchedule, result.requestsStartedWithinSchedule, result.p95Ms,
        result.persisted, result.lostAcknowledged, result.persistedWithoutClientAck, result.resolvedByKey, result.persistedNotTraceableByKey, result.duplicates,
        result.processed, result.drainSeconds, result.apiInstances, result.p50Ms, result.p99Ms, result.lastAcknowledgedAtSeconds,
        passed, passedOldCriterion = verdict.secondary.passedOldCriterion, verdict = verdict.criterion });
}
catch
{
    // Record the failure so the panel does not stay on "running" forever.
    try { await WriteProgress(new { run, tenant = tenantSlug, count, seconds, status = "failed", startedAtUtc, started = startedCount, completed = completedCount, acknowledged = acknowledgedCount, errors = errorCount, passed = false }); }
    catch (Exception writeError) { Console.Error.WriteLine($"failed-status write failed: {writeError.Message}"); }
    throw;
}
finally
{
    if (!safeToClean) Console.Error.WriteLine($"Load run {run} retains test rows because receipt reconciliation was not exact (for example, a commit without client ACK)");
    else
    {
    await Execute("DELETE FROM public.submission_outbox WHERE \"TenantId\"=@t AND \"ReceiptId\" IN (SELECT r.\"Id\" FROM public.submission_receipts r JOIN public.exam_submissions s ON (r.\"TenantId\",r.\"SubmissionId\")=(s.\"TenantId\",s.\"Id\") JOIN public.exam_attempts a ON (s.\"TenantId\",s.\"AttemptId\")=(a.\"TenantId\",a.\"Id\") WHERE a.\"ExamId\"=@e)", ("t", tenantId), ("e", examId));
    await Execute("DELETE FROM public.submission_receipts WHERE \"TenantId\"=@t AND \"SubmissionId\" IN (SELECT s.\"Id\" FROM public.exam_submissions s JOIN public.exam_attempts a ON (s.\"TenantId\",s.\"AttemptId\")=(a.\"TenantId\",a.\"Id\") WHERE a.\"ExamId\"=@e)", ("t", tenantId), ("e", examId));
    await Execute("DELETE FROM public.exam_submissions WHERE \"TenantId\"=@t AND \"AttemptId\" IN (SELECT \"Id\" FROM public.exam_attempts WHERE \"TenantId\"=@t AND \"ExamId\"=@e)", ("t", tenantId), ("e", examId));
    await Execute("DELETE FROM public.exam_attempts WHERE \"TenantId\"=@t AND \"ExamId\"=@e", ("t", tenantId), ("e", examId));
    await Execute("DELETE FROM public.app_users WHERE \"TenantId\"=@t AND \"StudentId\" IN (SELECT \"Id\" FROM public.students WHERE \"TenantId\"=@t AND \"StudentNumber\" LIKE @p)", ("t", tenantId), ("p", prefix + "%"));
    await Execute("DELETE FROM public.students WHERE \"TenantId\"=@t AND \"StudentNumber\" LIKE @p", ("t", tenantId), ("p", prefix + "%"));
    await Execute("DELETE FROM public.questions WHERE \"TenantId\"=@t AND \"ExamId\"=@e", ("t", tenantId), ("e", examId));
    await Execute("DELETE FROM public.exams WHERE \"TenantId\"=@t AND \"Id\"=@e", ("t", tenantId), ("e", examId));
    }
}
