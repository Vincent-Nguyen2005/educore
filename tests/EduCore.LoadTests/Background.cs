using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EduCore.Api;
using EduCore.Domain;
using Microsoft.Extensions.Configuration;
using Npgsql;

/// <summary>
/// P4 light background load: for every tenant slug, `active` temporary students keep an exam open, sync their draft
/// every 5 s (PUT /answers) and reload the attempt every 15 s. Rows are created with a run prefix and removed afterwards.
/// Usage: background &lt;seconds&gt; &lt;activePerTenant&gt; &lt;slug,slug,...&gt;
/// </summary>
public static class BackgroundLoad
{
    public static async Task<int> RunAsync(string[] args)
    {
        var seconds = int.Parse(args[0]);
        var active = int.Parse(args[1]);
        var slugs = args[2].Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (slugs.Any(s => !System.Text.RegularExpressions.Regex.IsMatch(s, "^[a-z][a-z0-9-]{0,30}$"))) throw new ArgumentException("bad slug");
        var cs = new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = 5434, Database = "educore_net", Username = "postgres",
            Password = Environment.GetEnvironmentVariable("EDUCORE_LOAD_DB_PASSWORD") ?? throw new InvalidOperationException("EDUCORE_LOAD_DB_PASSWORD") }.ConnectionString;
        var tokens = new TokenService(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = Environment.GetEnvironmentVariable("EDUCORE_LOAD_JWT_KEY") ?? throw new InvalidOperationException("EDUCORE_LOAD_JWT_KEY"),
            ["Jwt:Issuer"] = "EduCore.Local", ["Jwt:Audience"] = "EduCore.Frontend"
        }).Build());
        var run = Guid.NewGuid().ToString("N")[..10];
        var prefix = $"bg-{run}-";
        await using var db = new NpgsqlConnection(cs);
        await db.OpenAsync();
        async Task Exec(string sql, params (string, object)[] values)
        {
            await using var cmd = new NpgsqlCommand(sql, db);
            foreach (var (n, v) in values) cmd.Parameters.AddWithValue(n, v);
            await cmd.ExecuteNonQueryAsync();
        }
        var targets = new List<(string Slug, Guid Attempt, string Question, string Token)>();
        var exams = new List<(Guid Tenant, Guid Exam)>();
        try
        {
            foreach (var slug in slugs)
            {
                Guid tenantId;
                await using (var cmd = new NpgsqlCommand("SELECT \"Id\" FROM public.tenant_registry WHERE \"Slug\"=@s AND \"State\"='Active'", db))
                {
                    cmd.Parameters.AddWithValue("s", slug);
                    tenantId = await cmd.ExecuteScalarAsync() is Guid g ? g : throw new InvalidOperationException($"tenant {slug} not active");
                }
                var examId = Guid.NewGuid(); var questionId = Guid.NewGuid();
                exams.Add((tenantId, examId));
                await Exec("INSERT INTO public.exams (\"TenantId\",\"Id\",\"Title\",\"OpensAt\",\"ClosesAt\") VALUES (@t,@e,@title,now()-interval '1 minute',now()+interval '30 minutes')", ("t", tenantId), ("e", examId), ("title", $"Background {run}"));
                await Exec("INSERT INTO public.questions (\"TenantId\",\"Id\",\"ExamId\",\"Prompt\") VALUES (@t,@q,@e,'Background question')", ("t", tenantId), ("q", questionId), ("e", examId));
                await Exec("INSERT INTO public.students (\"TenantId\",\"Id\",\"StudentNumber\",\"FullName\") SELECT @t,gen_random_uuid(),@p || n,'Background Student' FROM generate_series(1,@n) n", ("t", tenantId), ("p", prefix), ("n", active));
                await Exec("INSERT INTO public.exam_attempts (\"TenantId\",\"Id\",\"ExamId\",\"StudentId\",\"Status\") SELECT @t,gen_random_uuid(),@e,\"Id\",'Open' FROM public.students WHERE \"TenantId\"=@t AND \"StudentNumber\" LIKE @p", ("t", tenantId), ("e", examId), ("p", prefix + "%"));
                await Exec("INSERT INTO public.app_users (\"TenantId\",\"Id\",\"Email\",\"PasswordHash\",\"Role\",\"Active\",\"StudentId\") SELECT @t,gen_random_uuid(),'bg-' || \"Id\" || '@example.test','load-test-disabled','Student',true,\"Id\" FROM public.students WHERE \"TenantId\"=@t AND \"StudentNumber\" LIKE @p", ("t", tenantId), ("p", prefix + "%"));
                await using var read = new NpgsqlCommand("SELECT a.\"Id\",a.\"StudentId\",u.\"Id\" FROM public.exam_attempts a JOIN public.app_users u ON (a.\"TenantId\",a.\"StudentId\")=(u.\"TenantId\",u.\"StudentId\") WHERE a.\"TenantId\"=@t AND a.\"ExamId\"=@e", db);
                read.Parameters.AddWithValue("t", tenantId); read.Parameters.AddWithValue("e", examId);
                await using var r = await read.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    targets.Add((slug, r.GetGuid(0), questionId.ToString(), tokens.Create(new AppUser { TenantId = tenantId, Id = r.GetGuid(2), StudentId = r.GetGuid(1), Email = "bg@example.test", PasswordHash = "x", Role = "Student" })));
            }
            using var http = new HttpClient { BaseAddress = new Uri(Environment.GetEnvironmentVariable("EDUCORE_LOAD_BASE_URL") ?? "http://127.0.0.1:8082"), Timeout = TimeSpan.FromSeconds(10) };
            var latencies = new ConcurrentBag<double>();
            var failures = 0; var requests = 0;
            var watch = Stopwatch.StartNew();
            var rng = new Random(11);
            var offsets = targets.Select(_ => rng.NextDouble() * 5).ToArray();
            await Task.WhenAll(targets.Select(async (t, i) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(offsets[i]));
                var seq = 0;
                while (watch.Elapsed.TotalSeconds < seconds)
                {
                    seq++;
                    async Task Send(HttpMethod method, string path, string? body)
                    {
                        using var req = new HttpRequestMessage(method, path);
                        req.Headers.Add("X-Tenant-Slug", t.Slug);
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t.Token);
                        if (body is not null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                        var started = Stopwatch.GetTimestamp();
                        Interlocked.Increment(ref requests);
                        try { using var res = await http.SendAsync(req); if (!res.IsSuccessStatusCode) Interlocked.Increment(ref failures); }
                        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Interlocked.Increment(ref failures); }
                        latencies.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    }
                    await Send(HttpMethod.Put, $"/api/exam-attempts/{t.Attempt}/answers", JsonSerializer.Serialize(new { sequence = seq, answers = new Dictionary<string, string> { [t.Question] = $"v{seq}" } }));
                    if (seq % 3 == 1) await Send(HttpMethod.Get, $"/api/exam-attempts/{t.Attempt}", null);
                    await Task.Delay(TimeSpan.FromSeconds(5));
                }
            }));
            var sorted = latencies.OrderBy(x => x).ToArray();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                run, tenants = slugs.Length, activePerTenant = active, seconds, requests, failures,
                requestsPerSecond = Math.Round(requests / watch.Elapsed.TotalSeconds, 1),
                p50Ms = sorted.Length == 0 ? 0 : Math.Round(sorted[sorted.Length / 2], 1),
                p95Ms = sorted.Length == 0 ? 0 : Math.Round(sorted[(int)Math.Ceiling(sorted.Length * .95) - 1], 1)
            }));
            return failures == 0 ? 0 : 1;
        }
        finally
        {
            foreach (var (tenant, exam) in exams)
            {
                await Exec("DELETE FROM public.exam_attempts WHERE \"TenantId\"=@t AND \"ExamId\"=@e", ("t", tenant), ("e", exam));
                await Exec("DELETE FROM public.questions WHERE \"TenantId\"=@t AND \"ExamId\"=@e", ("t", tenant), ("e", exam));
                await Exec("DELETE FROM public.exams WHERE \"TenantId\"=@t AND \"Id\"=@e", ("t", tenant), ("e", exam));
                await Exec("DELETE FROM public.app_users WHERE \"TenantId\"=@t AND \"StudentId\" IN (SELECT \"Id\" FROM public.students WHERE \"TenantId\"=@t AND \"StudentNumber\" LIKE @p)", ("t", tenant), ("p", prefix + "%"));
                await Exec("DELETE FROM public.students WHERE \"TenantId\"=@t AND \"StudentNumber\" LIKE @p", ("t", tenant), ("p", prefix + "%"));
            }
        }
    }

    /// <summary>Opens n unpooled idle connections and holds them (for measuring PostgreSQL memory per backend).</summary>
    public static async Task<int> IdleConnectionsAsync(string[] args)
    {
        var n = int.Parse(args[0]); var hold = int.Parse(args[1]);
        var cs = new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = 5434, Database = args.Length > 2 ? args[2] : "educore_net", Username = "postgres", Pooling = false,
            Password = Environment.GetEnvironmentVariable("EDUCORE_LOAD_DB_PASSWORD") ?? throw new InvalidOperationException("EDUCORE_LOAD_DB_PASSWORD") }.ConnectionString;
        var connections = new List<NpgsqlConnection>();
        try
        {
            for (var i = 0; i < n; i++)
            {
                var c = new NpgsqlConnection(cs); await c.OpenAsync();
                // Touch the catalog like an application backend would (loads relcache for the main tables).
                await using (var cmd = new NpgsqlCommand("SELECT count(*) FROM public.students WHERE false", c)) await cmd.ExecuteScalarAsync();
                connections.Add(c);
            }
            Console.WriteLine($"OPEN {connections.Count}");
            await Task.Delay(TimeSpan.FromSeconds(hold));
            return 0;
        }
        finally { foreach (var c in connections) await c.DisposeAsync(); }
    }
}
