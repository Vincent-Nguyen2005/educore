using System.Text.Json;
using EduCore.Domain;
using StackExchange.Redis;

namespace EduCore.Api;

public sealed class RedisExamCache(IConfiguration config, ILogger<RedisExamCache> logger) : IAsyncDisposable
{
    private ConnectionMultiplexer? _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private async Task<IDatabase?> DatabaseAsync()
    {
        var endpoint = config["Redis:Endpoint"];
        if (string.IsNullOrWhiteSpace(endpoint)) return null;
        if (_connection?.IsConnected == true) return _connection.GetDatabase();
        await _gate.WaitAsync();
        try
        {
            if (_connection?.IsConnected == true) return _connection.GetDatabase();
            _connection?.Dispose();
            _connection = await ConnectionMultiplexer.ConnectAsync(new ConfigurationOptions
            {
                EndPoints = { endpoint }, AbortOnConnectFail = false, ConnectTimeout = 1000, SyncTimeout = 1000
            });
            return _connection.IsConnected ? _connection.GetDatabase() : null;
        }
        catch (RedisException ex)
        {
            logger.LogWarning(ex, "Redis unavailable; exam reads use PostgreSQL");
            return null;
        }
        finally { _gate.Release(); }
    }

    public async Task<List<Question>?> GetQuestionsAsync(Guid tenantId, Guid examId)
    {
        try
        {
            var db = await DatabaseAsync();
            if (db is null) return null;
            var value = await db.StringGetAsync($"tenant:{tenantId}:exam:{examId}:questions");
            return value.IsNull ? null : JsonSerializer.Deserialize<List<Question>>((string)value!);
        }
        catch (RedisException ex) { logger.LogWarning(ex, "Redis read failed; using PostgreSQL"); return null; }
    }

    public async Task SetQuestionsAsync(Guid tenantId, Guid examId, List<Question> questions)
    {
        try
        {
            var db = await DatabaseAsync();
            if (db is not null) await db.StringSetAsync($"tenant:{tenantId}:exam:{examId}:questions", JsonSerializer.Serialize(questions), TimeSpan.FromMinutes(1));
        }
        catch (RedisException ex) { logger.LogWarning(ex, "Redis write failed; PostgreSQL remains authoritative"); }
    }

    public async Task InvalidateAsync(Guid tenantId, Guid examId)
    {
        try
        {
            var db = await DatabaseAsync();
            if (db is not null) await db.KeyDeleteAsync($"tenant:{tenantId}:exam:{examId}:questions");
        }
        catch (RedisException ex) { logger.LogWarning(ex, "Redis invalidation failed; short TTL limits stale data"); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null) await _connection.DisposeAsync();
        _gate.Dispose();
    }
}
