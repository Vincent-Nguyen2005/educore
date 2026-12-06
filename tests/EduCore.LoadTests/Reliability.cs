using Microsoft.Extensions.Configuration;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EduCore.Api;
using EduCore.Domain;
using Npgsql;

/// <summary>
/// P3 reliability run. N virtual students behave like the browser client (StudentExam.tsx): one answer per second is
/// stored locally, a fixed 5 s tick syncs the full local draft (PUT /answers, monotonic sequence), and the final submit
/// reuses one Idempotency-Key with retries + receipt lookup. Containers are restarted on a schedule while the run is in
/// progress. Measured: unsynced work per student (seconds), acknowledged autosaves lost by the server, receipts lost,
/// and recovery times. Uses the isolated `loadtest` tenant and removes its rows afterwards.
/// </summary>
public static class ReliabilityTest
{
    sealed class Student
    {
        public required Guid Attempt; public required string Token; public required double FinishAt; public readonly Guid Key = Guid.NewGuid();
        public int LocalSeq; public double FirstUnackedAt = -1; public int AckedSeq; public double MaxUnsynced; public bool Submitted;
        public Guid Receipt; public int SubmitTries; public bool InFlight; public readonly object Gate = new();
        public readonly Dictionary<string, string> Answers = new();
        public double LastAckAt;
        public readonly List<double> AnswerAt = new();
    }

    sealed record Event(string Service, string Container, double At);

    public static async Task<int> RunAsync(string[] args)
    {
        var count = args.Length > 0 ? int.Parse(args[0]) : 200;
        var duration = args.Length > 1 ? int.Parse(args[1]) : 150;
        var schedule = args.Length > 2 ? args[2] : "api@30,worker@60,redis@90";
        const string tenantSlug = "loadtest";
        var containers = new Dictionary<string, string> { ["api"] = "educore-net-api-1", ["worker"] = "educore-net-worker-1", ["redis"] = "educore-net-redis-1", ["db"] = "educore-net-db-1" };
        var events = schedule.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('@'))
            .Select(p => new Event(p[0], containers[p[0]], double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture))).OrderBy(e => e.At).ToList();
        var dbPassword = Environment.GetEnvironmentVariable("EDUCORE_LOAD_DB_PASSWORD") ?? throw new InvalidOperationException("EDUCORE_LOAD_DB_PASSWORD is required");
        var jwtKey = Environment.GetEnvironmentVariable("EDUCORE_LOAD_JWT_KEY") ?? throw new InvalidOperationException("EDUCORE_LOAD_JWT_KEY is required");
        var baseUrl = Environment.GetEnvironmentVariable("EDUCORE_LOAD_BASE_URL") ?? "http://127.0.0.1:8082";
        var cs = new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = 5434, Database = "educore_net", Username = "postgres", Password = dbPassword }.ConnectionString;
        var tokens = new TokenService(new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Jwt:Key"] = jwtKey, ["Jwt:Issuer"] = "EduCore.Local", ["Jwt:Audience"] = "EduCore.Frontend" }).Build());

        async Task<T> Db<T>(Func<NpgsqlConnection, Task<T>> work)
        {
            // Fresh connection per call: the database container itself may be restarted by a schedule entry.
            for (var attempt = 1; ; attempt++)
            {
                try { await using var c = new NpgsqlConnection(cs); await c.OpenAsync(); return await work(c); }
                catch (NpgsqlException) when (attempt < 30) { await Task.Delay(1000); }
            }
        }
        async Task Exec(string sql, params (string, object)[] values) => await Db(async c =>
        {
            await using var cmd = new NpgsqlCommand(sql, c);
            foreach (var (n, v) in values) cmd.Parameters.AddWithValue(n, v);
            return await cmd.ExecuteNonQueryAsync();
        });

        var tenantId = await Db(async c =>
        {
            await using var cmd = new NpgsqlCommand("SELECT \"Id\" FROM public.tenant_registry WHERE \"Slug\"=@s AND \"State\"='Active'", c);
            cmd.Parameters.AddWithValue("s", tenantSlug);
            return await cmd.ExecuteScalarAsync() is Guid g ? g : throw new InvalidOperationException("tenant loadtest is not active");
        });
        var run = Guid.NewGuid().ToString("N")[..12];
        var prefix = $"rel-{run}-";
        var examId = Guid.NewGuid();
        var questionCount = duration + 5;
        var students = new List<Student>();
        var keepRows = false;
        try
        {
            await Exec("INSERT INTO public.exams (\"TenantId\",\"Id\",\"Title\",\"OpensAt\",\"ClosesAt\") VALUES (@t,@e,@title,now()-interval '1 minute',now()+interval '40 minutes')",
                ("t", tenantId), ("e", examId), ("title", $"Reliability {run}"));
            await Exec("INSERT INTO public.questions (\"TenantId\",\"Id\",\"ExamId\",\"Prompt\") SELECT @t,gen_random_uuid(),@e,'Câu ' || n FROM generate_series(1,@n) n",
                ("t", tenantId), ("e", examId), ("n", questionCount));
            await Exec("INSERT INTO public.students (\"TenantId\",\"Id\",\"StudentNumber\",\"FullName\") SELECT @t,gen_random_uuid(),@p || n,'Reliability Student' FROM generate_series(1,@n) n",
                ("t", tenantId), ("p", prefix), ("n", count));
            await Exec("INSERT INTO public.exam_attempts (\"TenantId\",\"Id\",\"ExamId\",\"StudentId\",\"Status\") SELECT @t,gen_random_uuid(),@e,\"Id\",'Open' FROM public.students WHERE \"TenantId\"=@t AND \"StudentNumber\" LIKE @p",
                ("t", tenantId), ("e", examId), ("p", prefix + "%"));
            await Exec("INSERT INTO public.app_users (\"TenantId\",\"Id\",\"Email\",\"PasswordHash\",\"Role\",\"Active\",\"StudentId\") SELECT @t,gen_random_uuid(),'rel-' || \"Id\" || '@example.test','load-test-disabled','Student',true,\"Id\" FROM public.students WHERE \"TenantId\"=@t AND \"StudentNumber\" LIKE @p",
                ("t", tenantId), ("p", prefix + "%"));
            var questionIds = await Db(async c =>
            {
                var list = new List<string>();
                await using var cmd = new NpgsqlCommand("SELECT \"Id\" FROM public.questions WHERE \"TenantId\"=@t AND \"ExamId\"=@e ORDER BY \"Prompt\"", c);
                cmd.Parameters.AddWithValue("t", tenantId); cmd.Parameters.AddWithValue("e", examId);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) list.Add(r.GetGuid(0).ToString());
                return list;
            });
            await Db(async c =>
            {
                await using var cmd = new NpgsqlCommand("SELECT a.\"Id\",a.\"StudentId\",u.\"Id\" FROM public.exam_attempts a JOIN public.app_users u ON (a.\"TenantId\",a.\"StudentId\")=(u.\"TenantId\",u.\"StudentId\") WHERE a.\"TenantId\"=@t AND a.\"ExamId\"=@e ORDER BY a.\"Id\"", c);
                cmd.Parameters.AddWithValue("t", tenantId); cmd.Parameters.AddWithValue("e", examId);
                await using var r = await cmd.ExecuteReaderAsync();
                var i = 0;
                while (await r.ReadAsync())
                {
                    var user = new AppUser { TenantId = tenantId, Id = r.GetGuid(2), StudentId = r.GetGuid(1), Email = "rel@example.test", PasswordHash = "x", Role = "Student" };
                    // Submissions are spread over [20 s, duration-10 s] so every restart window contains submits.
                    students.Add(new Student { Attempt = r.GetGuid(0), Token = tokens.Create(user), FinishAt = 20 + (duration - 30) * (double)i / Math.Max(1, count - 1) });
                    i++;
                }
                return 0;
            });

            using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 400, PooledConnectionLifetime = TimeSpan.FromSeconds(30) })
            { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(10) };
            HttpRequestMessage Req(HttpMethod m, string path, Student s, string? body = null)
            {
                var req = new HttpRequestMessage(m, path);
                req.Headers.Add("X-Tenant-Slug", tenantSlug);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.Token);
                if (body is not null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                return req;
            }

            var watch = Stopwatch.StartNew();
            double Now() => watch.Elapsed.TotalSeconds;
            var pauseSync = false;
            var okTimes = new ConcurrentQueue<double>();
            var failTimes = new ConcurrentQueue<double>();
            var syncRequests = 0; var syncFailures = 0;
            var statusCodes = new ConcurrentDictionary<string, int>();
            void Code(string kind, int code) => statusCodes.AddOrUpdate($"{kind}:{code}", 1, (_, v) => v + 1);

            async Task Sync(Student s)
            {
                string body; int seq;
                lock (s.Gate)
                {
                    if (s.InFlight || s.Submitted || s.LocalSeq <= s.AckedSeq || pauseSync) return;
                    s.InFlight = true; seq = s.LocalSeq;
                    body = JsonSerializer.Serialize(new { sequence = seq, answers = s.Answers });
                }
                Interlocked.Increment(ref syncRequests);
                try
                {
                    using var res = await http.SendAsync(Req(HttpMethod.Put, $"/api/exam-attempts/{s.Attempt}/answers", s, body));
                    Code("sync", (int)res.StatusCode);
                    if (res.IsSuccessStatusCode)
                    {
                        okTimes.Enqueue(Now());
                        lock (s.Gate)
                        {
                            s.AckedSeq = Math.Max(s.AckedSeq, seq); s.LastAckAt = Now();
                            s.FirstUnackedAt = s.LocalSeq > s.AckedSeq ? s.AnswerAt[s.AckedSeq] : -1;
                        }
                    }
                    else { Interlocked.Increment(ref syncFailures); failTimes.Enqueue(Now()); }
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Code("sync", 0); Interlocked.Increment(ref syncFailures); failTimes.Enqueue(Now()); }
                finally { lock (s.Gate) s.InFlight = false; }
            }

            async Task Submit(Student s)
            {
                string body;
                lock (s.Gate) body = JsonSerializer.Serialize(new { idempotencyKey = s.Key, answers = s.Answers });
                var started = Now();
                while (Now() - started < 180)
                {
                    s.SubmitTries++;
                    try
                    {
                        using var req = Req(HttpMethod.Post, $"/api/exam-attempts/{s.Attempt}/submit", s, body);
                        req.Headers.Add("Idempotency-Key", s.Key.ToString());
                        using var res = await http.SendAsync(req);
                        Code("submit", (int)res.StatusCode);
                        if (res.StatusCode == HttpStatusCode.Accepted)
                        {
                            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                            s.Receipt = doc.RootElement.GetProperty("id").GetGuid(); okTimes.Enqueue(Now()); return;
                        }
                        failTimes.Enqueue(Now());
                    }
                    catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Code("submit", 0); failTimes.Enqueue(Now()); }
                    // Ambiguous outcome: look the receipt up by the same key before retrying (as the browser does).
                    try
                    {
                        using var look = await http.SendAsync(Req(HttpMethod.Get, $"/api/receipts/by-key/{s.Key}", s));
                        if (look.StatusCode == HttpStatusCode.OK)
                        {
                            using var doc = JsonDocument.Parse(await look.Content.ReadAsStringAsync());
                            s.Receipt = doc.RootElement.GetProperty("id").GetGuid(); return;
                        }
                    }
                    catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(5, Math.Pow(2, Math.Min(s.SubmitTries, 3)) / 2)));
                }
            }

            var submitTasks = new ConcurrentBag<Task>();
            var rng = new Random(7);
            var phase = students.Select(_ => rng.NextDouble() * 5).ToArray();
            var eventResults = new List<object>();
            using var cts = new CancellationTokenSource();

            // Per-student loop: answer once per second (local), sync on a fixed 5 s tick, submit at FinishAt.
            var loops = students.Select((s, index) => Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(phase[index] / 5));
                var nextSync = phase[index];
                var k = 0;
                while (!cts.IsCancellationRequested)
                {
                    var t = Now();
                    if (t >= s.FinishAt) { lock (s.Gate) s.Submitted = true; submitTasks.Add(Submit(s)); return; }
                    lock (s.Gate)
                    {
                        if (k < questionIds.Count) { s.Answers[questionIds[k]] = (k % 4) switch { 0 => "A", 1 => "B", 2 => "C", _ => "D" }; k++; }
                        s.LocalSeq++; s.AnswerAt.Add(t);
                        if (s.FirstUnackedAt < 0) s.FirstUnackedAt = t;
                        s.MaxUnsynced = Math.Max(s.MaxUnsynced, s.LocalSeq > s.AckedSeq ? t - s.FirstUnackedAt : 0);
                    }
                    if (t >= nextSync) { nextSync += 5; _ = Sync(s); }
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(0.05, Math.Ceiling(Now() + 1e-6) - Now())));
                }
            })).ToArray();

            // Unsynced-window sampler (covers students whose last sync is failing).
            var sampler = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    var t = Now();
                    foreach (var s in students) lock (s.Gate)
                        if (!s.Submitted && s.LocalSeq > s.AckedSeq && s.FirstUnackedAt >= 0) s.MaxUnsynced = Math.Max(s.MaxUnsynced, t - s.FirstUnackedAt);
                    await Task.Delay(250);
                }
            });

            foreach (var ev in events)
            {
                var wait = ev.At - Now();
                if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait));
                var startedAt = Now();
                var restart = Process.Start(new ProcessStartInfo("docker", ["restart", ev.Container]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
                await restart.WaitForExitAsync();
                var restartDone = Now();
                // Recovery = first successful request after the last failure that followed the restart command.
                double? recovered = null;
                var deadline = Now() + 45;
                while (Now() < deadline)
                {
                    var lastFail = failTimes.Where(x => x >= startedAt).DefaultIfEmpty(startedAt).Max();
                    var okAfter = okTimes.Where(x => x > lastFail).DefaultIfEmpty(-1).Min();
                    if (okAfter > 0 && Now() - lastFail > 3) { recovered = okAfter; break; }
                    await Task.Delay(250);
                }
                // Probe: pause syncing, then compare each open student's last acknowledged sequence with what the server
                // now returns. A lower server revision would mean an acknowledged autosave was lost by the restart.
                pauseSync = true;
                await Task.Delay(1500);
                var open = students.Where(s => !s.Submitted && s.AckedSeq > 0).ToList();
                var lost = new ConcurrentBag<int>();
                var probeErrors = 0;
                await Parallel.ForEachAsync(open, new ParallelOptions { MaxDegreeOfParallelism = 50 }, async (s, ct) =>
                {
                    int acked; lock (s.Gate) acked = s.AckedSeq;
                    try
                    {
                        using var res = await http.SendAsync(Req(HttpMethod.Get, $"/api/exam-attempts/{s.Attempt}", s), ct);
                        if (!res.IsSuccessStatusCode) { Interlocked.Increment(ref probeErrors); return; }
                        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                        var revision = doc.RootElement.GetProperty("attempt").GetProperty("answerRevision").GetInt64();
                        lost.Add((int)Math.Max(0, acked - revision));
                    }
                    catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Interlocked.Increment(ref probeErrors); }
                });
                pauseSync = false;
                var probeEnd = Now();
                // All open students synced again (ack later than the restart).
                double? allSynced = null;
                var syncDeadline = Now() + 15;
                while (Now() < syncDeadline)
                {
                    var pending = students.Where(s => !s.Submitted && s.LastAckAt < probeEnd).ToList();
                    if (pending.Count == 0) { allSynced = Now(); break; }
                    await Task.Delay(250);
                }
                var maxUnsyncedNow = students.Select(s => s.MaxUnsynced).Max();
                eventResults.Add(new
                {
                    service = ev.Service, container = ev.Container, at = Math.Round(startedAt, 1),
                    dockerRestartSeconds = Math.Round(restartDone - startedAt, 2),
                    recoverySeconds = recovered is null ? (double?)null : Math.Round(recovered.Value - startedAt, 2),
                    probedStudents = open.Count, probeErrors,
                    studentsWithLostAckedAutosave = lost.Count(x => x > 0),
                    lostAckedAutosaveSecondsTotal = lost.Sum(), lostAckedAutosaveSecondsMax = lost.DefaultIfEmpty(0).Max(),
                    allOpenStudentsResyncedSecondsAfterProbe = allSynced is null ? (double?)null : Math.Round(allSynced.Value - probeEnd, 2),
                    maxUnsyncedSecondsSoFar = Math.Round(maxUnsyncedNow, 2)
                });
                Console.WriteLine($"event {ev.Service}@{ev.At}: restart {restartDone - startedAt:F1}s, recovered {(recovered is null ? "n/a" : (recovered - startedAt)?.ToString("F1"))}s, lost acked autosave {lost.Sum()}s over {open.Count} open students");
            }

            await Task.WhenAll(loops);
            await Task.WhenAll(submitTasks.ToArray());
            cts.Cancel();
            await sampler;
            var answeringEnded = Now();

            // Receipts: every acknowledged receipt must exist and be processed by the (restarted) worker.
            var acked = students.Where(s => s.Receipt != Guid.Empty).Select(s => s.Receipt).ToHashSet();
            var drain = Stopwatch.StartNew();
            HashSet<Guid> stored = []; long processed = 0, persisted = 0, distinct = 0;
            while (drain.Elapsed < TimeSpan.FromMinutes(4))
            {
                (stored, processed, persisted, distinct) = await Db(async c =>
                {
                    var ids = new HashSet<Guid>(); long p = 0;
                    await using (var cmd = new NpgsqlCommand("SELECT r.\"Id\", r.\"Status\" FROM public.submission_receipts r JOIN public.exam_submissions s ON (r.\"TenantId\",r.\"SubmissionId\")=(s.\"TenantId\",s.\"Id\") JOIN public.exam_attempts a ON (s.\"TenantId\",s.\"AttemptId\")=(a.\"TenantId\",a.\"Id\") WHERE a.\"TenantId\"=@t AND a.\"ExamId\"=@e", c))
                    {
                        cmd.Parameters.AddWithValue("t", tenantId); cmd.Parameters.AddWithValue("e", examId);
                        await using var r = await cmd.ExecuteReaderAsync();
                        while (await r.ReadAsync()) { ids.Add(r.GetGuid(0)); if (r.GetString(1) == "Processed") p++; }
                    }
                    await using var cnt = new NpgsqlCommand("SELECT count(*), count(DISTINCT \"AttemptId\") FROM public.exam_submissions WHERE \"TenantId\"=@t AND \"AttemptId\" IN (SELECT \"Id\" FROM public.exam_attempts WHERE \"TenantId\"=@t AND \"ExamId\"=@e)", c);
                    cnt.Parameters.AddWithValue("t", tenantId); cnt.Parameters.AddWithValue("e", examId);
                    await using var rr = await cnt.ExecuteReaderAsync(); await rr.ReadAsync();
                    return (ids, p, rr.GetInt64(0), rr.GetInt64(1));
                });
                if (processed >= acked.Count && acked.Count == count) break;
                await Task.Delay(1000);
            }
            var unsynced = students.Select(s => s.MaxUnsynced).OrderBy(x => x).ToArray();
            var lostReceipts = acked.Except(stored).Count();
            var totalLostAcked = eventResults.Sum(e => (int)e.GetType().GetProperty("lostAckedAutosaveSecondsTotal")!.GetValue(e)!);
            var maxLostAcked = eventResults.Select(e => (int)e.GetType().GetProperty("lostAckedAutosaveSecondsMax")!.GetValue(e)!).DefaultIfEmpty(0).Max();
            var result = new
            {
                run, tenant = tenantSlug, students = count, durationSeconds = duration, schedule, answerRatePerStudentPerSecond = 1, clientSyncIntervalSeconds = 5,
                totalAnswers = students.Sum(s => s.LocalSeq), syncRequests, syncFailures, statusCodes = new SortedDictionary<string, int>(statusCodes),
                events = eventResults,
                workLostIfDeviceAlsoFailed = new
                {
                    description = "max seconds of answers held only on the device (not yet acknowledged by the server) per student",
                    maxSeconds = Math.Round(unsynced[^1], 2), p95Seconds = Math.Round(unsynced[(int)Math.Ceiling(unsynced.Length * .95) - 1], 2),
                    medianSeconds = Math.Round(unsynced[unsynced.Length / 2], 2)
                },
                acknowledgedAutosaveLost = new { totalSeconds = totalLostAcked, maxSecondsPerStudent = maxLostAcked },
                receipts = new
                {
                    submitted = count, clientAcknowledged = acked.Count, stored = stored.Count, processed, lost = lostReceipts,
                    duplicates = persisted - distinct, neverAcknowledged = count - acked.Count,
                    submitRetries = students.Sum(s => Math.Max(0, s.SubmitTries - 1)), drainSecondsAfterAnswering = Math.Round(drain.Elapsed.TotalSeconds, 2)
                },
                criteria = new
                {
                    workLostAtMost30s = unsynced[^1] <= 30 && maxLostAcked <= 30,
                    zeroLostReceipts = lostReceipts == 0 && acked.Count == count,
                    allProcessed = processed == count
                },
                finishedAtSeconds = Math.Round(answeringEnded, 1)
            };
            var output = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
            Console.WriteLine(output);
            var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "results"));
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, $"reliability-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{run}.json"), output);
            keepRows = !(lostReceipts == 0 && processed == count);
            return result.criteria.workLostAtMost30s && result.criteria.zeroLostReceipts && result.criteria.allProcessed ? 0 : 1;
        }
        finally
        {
            if (keepRows) Console.Error.WriteLine($"Reliability run {run} keeps its rows in tenant loadtest for inspection.");
            else
            {
                await Exec("DELETE FROM public.submission_outbox WHERE \"TenantId\"=@t AND \"ReceiptId\" IN (SELECT r.\"Id\" FROM public.submission_receipts r JOIN public.exam_submissions s ON (r.\"TenantId\",r.\"SubmissionId\")=(s.\"TenantId\",s.\"Id\") JOIN public.exam_attempts a ON (s.\"TenantId\",s.\"AttemptId\")=(a.\"TenantId\",a.\"Id\") WHERE a.\"ExamId\"=@e)", ("t", tenantId), ("e", examId));
                await Exec("DELETE FROM public.submission_receipts WHERE \"TenantId\"=@t AND \"SubmissionId\" IN (SELECT s.\"Id\" FROM public.exam_submissions s JOIN public.exam_attempts a ON (s.\"TenantId\",s.\"AttemptId\")=(a.\"TenantId\",a.\"Id\") WHERE a.\"ExamId\"=@e)", ("t", tenantId), ("e", examId));
                await Exec("DELETE FROM public.exam_submissions WHERE \"TenantId\"=@t AND \"AttemptId\" IN (SELECT \"Id\" FROM public.exam_attempts WHERE \"TenantId\"=@t AND \"ExamId\"=@e)", ("t", tenantId), ("e", examId));
                await Exec("DELETE FROM public.exam_attempts WHERE \"TenantId\"=@t AND \"ExamId\"=@e", ("t", tenantId), ("e", examId));
                await Exec("DELETE FROM public.app_users WHERE \"TenantId\"=@t AND \"StudentId\" IN (SELECT \"Id\" FROM public.students WHERE \"TenantId\"=@t AND \"StudentNumber\" LIKE @p)", ("t", tenantId), ("p", prefix + "%"));
                await Exec("DELETE FROM public.students WHERE \"TenantId\"=@t AND \"StudentNumber\" LIKE @p", ("t", tenantId), ("p", prefix + "%"));
                await Exec("DELETE FROM public.questions WHERE \"TenantId\"=@t AND \"ExamId\"=@e", ("t", tenantId), ("e", examId));
                await Exec("DELETE FROM public.exams WHERE \"TenantId\"=@t AND \"Id\"=@e", ("t", tenantId), ("e", examId));
            }
        }
    }
}
