// Simulated external plagiarism checker: random 1–5 s latency, occasional 5xx, similarity 0–100 % (stable per text).
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

if (args.Contains("--health"))
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try { return (await client.GetAsync("http://127.0.0.1:8080/health")).IsSuccessStatusCode ? 0 : 1; } catch { return 1; }
}
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
var failureRate = double.TryParse(app.Configuration["Mock:FailureRate"], NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0.2;
var minDelay = app.Configuration.GetValue("Mock:MinDelayMs", 1000);
var maxDelay = app.Configuration.GetValue("Mock:MaxDelayMs", 5000);
var calls = 0L;
app.MapGet("/health", () => Results.Ok(new { status = "ok", calls = Interlocked.Read(ref calls) }));
app.MapPost("/check", async (CheckRequest request, CancellationToken ct) =>
{
    Interlocked.Increment(ref calls);
    if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 20000) return Results.BadRequest();
    await Task.Delay(Random.Shared.Next(minDelay, maxDelay + 1), ct);
    if (Random.Shared.NextDouble() < failureRate) return Results.StatusCode(Random.Shared.Next(2) == 0 ? 500 : 503);
    var hash = SHA256.HashData(Encoding.UTF8.GetBytes(request.Text.Trim().ToLowerInvariant()));
    var similarity = Math.Round(BitConverter.ToUInt16(hash, 0) / 65535.0 * 100, 1);
    return Results.Ok(new { similarity, engine = "plagiarism-mock/1.0", checkedAt = DateTimeOffset.UtcNow });
});
app.Run();
return 0;

record CheckRequest(string Text);
