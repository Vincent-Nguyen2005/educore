using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EduCore.Domain;
using EduCore.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EduCore.Api;

// Delivery is independent of the exam receipt/worker ACK. A plugin outage cannot roll back a submission.
public sealed class PluginDispatchWorker(IServiceScopeFactory scopes, TenantCatalog catalog, IConfiguration config,
    IHttpClientFactory clients, ILogger<PluginDispatchWorker> logger) : BackgroundService
{
    private DateTimeOffset _circuitUntil;
    private int _consecutiveFailures;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var uri = new Uri(config["Plugin:Notification:Uri"] ?? throw new InvalidOperationException("Plugin endpoint missing"));
        if (uri.Scheme != Uri.UriSchemeHttp || uri.Host != "net-notification-plugin" || uri.Port != 8080 ||
            uri.AbsolutePath != "/v1/submissions" || uri.UserInfo.Length > 0)
            throw new InvalidOperationException("Notification plugin endpoint must be the configured internal service");
        var key = config["Plugin:SharedKey"] ?? throw new InvalidOperationException("Plugin signing key missing");
        if (Encoding.UTF8.GetByteCount(key) < 32) throw new InvalidOperationException("Plugin signing key is too short");
        using var client = clients.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(2);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (DateTimeOffset.UtcNow < _circuitUntil)
                {
                    await Task.Delay(1000, ct);
                    continue;
                }
                var worked = false;
                foreach (var slug in catalog.Slugs)
                {
                    var definition = catalog.Find(slug);
                    if (definition is null) continue;
                    using var scope = scopes.CreateScope();
                    scope.ServiceProvider.GetRequiredService<TenantContext>().Set(definition);
                    var session = scope.ServiceProvider.GetRequiredService<TenantDbSession>();
                    var pending = await session.RunAsync(db => db.PluginDeliveries.AsNoTracking()
                        .Where(x => (x.Status == "Pending" || x.Status == "Retry") && x.NextAttemptAt <= DateTimeOffset.UtcNow)
                        .OrderBy(x => x.NextAttemptAt).Take(20).ToListAsync(ct), ct);
                    foreach (var item in pending)
                    {
                        worked = true;
                        await DeliverAsync(session, client, uri, key, item, ct);
                        if (DateTimeOffset.UtcNow < _circuitUntil) break;
                    }
                    if (DateTimeOffset.UtcNow < _circuitUntil) break;
                }
                if (!worked) await Task.Delay(500, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Plugin dispatch loop failed");
                await Task.Delay(2000, ct);
            }
        }
    }

    private async Task DeliverAsync(TenantDbSession session, HttpClient client, Uri uri, string key, PluginDelivery item, CancellationToken ct)
    {
        var enabled = await session.RunAsync(db => db.TenantPlugins.AsNoTracking()
            .AnyAsync(x => x.PluginId == item.PluginId && x.State == "Enabled" &&
                db.PluginCatalog.Any(c => c.Id == x.PluginId && c.Approved && c.MinCoreVersion <= 1), ct), ct);
        if (!enabled)
        {
            await UpdateAsync(session, item, "Skipped", null, ct);
            return;
        }
        try
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { tenantId = item.TenantId, receiptId = item.ReceiptId,
                eventType = "submission.accepted", pluginId = item.PluginId });
            var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), payload);
            using var request = new HttpRequestMessage(HttpMethod.Post, uri);
            request.Content = new ByteArrayContent(payload);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            request.Headers.Add("X-EduCore-Signature", Convert.ToHexString(mac));
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
            _consecutiveFailures = 0;
            await UpdateAsync(session, item, "Delivered", null, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _consecutiveFailures++;
            if (_consecutiveFailures >= 3) _circuitUntil = DateTimeOffset.UtcNow.AddSeconds(15);
            var attempts = item.Attempts + 1;
            await UpdateAsync(session, item, attempts >= 5 ? "Dead" : "Retry", ex.GetType().Name, ct);
            logger.LogWarning("Plugin delivery failed for receipt {ReceiptId}; attempt {Attempt}", item.ReceiptId, attempts);
        }
    }

    private static async Task UpdateAsync(TenantDbSession session, PluginDelivery item, string status, string? error, CancellationToken ct)
    {
        await session.RunAsync(async db =>
        {
            var row = await db.PluginDeliveries.SingleAsync(x => x.Id == item.Id, ct);
            if (row.Status is not ("Pending" or "Retry")) return true;
            row.Status = status;
            row.Attempts++;
            row.LastError = error;
            row.NextAttemptAt = DateTimeOffset.UtcNow.AddSeconds(Math.Min(60, 1 << Math.Min(row.Attempts, 5)));
            if (status is "Delivered" or "Skipped" or "Dead") row.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
    }
}
