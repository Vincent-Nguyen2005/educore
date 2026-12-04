using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args.Contains("--health"))
{
    using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
    try { Environment.ExitCode = (await probe.GetAsync("http://127.0.0.1:8080/health/live")).IsSuccessStatusCode ? 0 : 1; }
    catch { Environment.ExitCode = 1; }
    return;
}
var builder = WebApplication.CreateBuilder(args);
var key = builder.Configuration["Plugin:SharedKey"] ?? throw new InvalidOperationException("Plugin signing key required");
if (Encoding.UTF8.GetByteCount(key) < 32) throw new InvalidOperationException("Plugin signing key is too short");
var path = builder.Configuration["Plugin:StorePath"] ?? "/data/notifications.jsonl";
Directory.CreateDirectory(Path.GetDirectoryName(path)!);
var seen = new HashSet<string>(StringComparer.Ordinal);
if (File.Exists(path))
{
    foreach (var line in File.ReadLines(path))
    {
        var record = JsonSerializer.Deserialize<NotificationRecord>(line);
        if (record is not null) seen.Add($"{record.TenantId}:{record.ReceiptId}");
    }
}
var gate = new SemaphoreSlim(1, 1);
var app = builder.Build();
app.MapGet("/health/live", () => Results.Ok(new { status = "ready" }));
app.MapPost("/v1/submissions", async (HttpRequest request, CancellationToken ct) =>
{
    var buffer = new byte[1025];
    var length = 0;
    while (length < buffer.Length)
    {
        var read = await request.Body.ReadAsync(buffer.AsMemory(length), ct);
        if (read == 0) break;
        length += read;
    }
    if (length == buffer.Length) return Results.StatusCode(413);
    var supplied = request.Headers["X-EduCore-Signature"].ToString();
    byte[] signature;
    try { signature = Convert.FromHexString(supplied); }
    catch (FormatException) { return Results.Unauthorized(); }
    var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), buffer.AsSpan(0, length));
    if (signature.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(signature, expected))
        return Results.Unauthorized();
    PluginEvent? message;
    try { message = JsonSerializer.Deserialize<PluginEvent>(buffer.AsSpan(0, length), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
    catch (JsonException) { return Results.BadRequest(); }
    if (message is null || message.TenantId == Guid.Empty || message.ReceiptId == Guid.Empty ||
        message.EventType != "submission.accepted" || message.PluginId != "notification") return Results.BadRequest();
    var id = $"{message.TenantId}:{message.ReceiptId}";
    await gate.WaitAsync(ct);
    try
    {
        if (seen.Contains(id)) return Results.Ok(new { duplicate = true });
        var record = new NotificationRecord(message.TenantId, message.ReceiptId, DateTimeOffset.UtcNow);
        var line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(record) + "\n");
        await using var file = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.Read,
            Options = FileOptions.WriteThrough
        });
        await file.WriteAsync(line, ct);
        file.Flush(flushToDisk: true);
        seen.Add(id);
        return Results.Accepted();
    }
    finally { gate.Release(); }
});
app.Run();

public sealed record PluginEvent(Guid TenantId, Guid ReceiptId, string EventType, string PluginId);
public sealed record NotificationRecord(Guid TenantId, Guid ReceiptId, DateTimeOffset RecordedAt);
