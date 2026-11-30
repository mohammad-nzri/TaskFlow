using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TaskFlow.Application.Caching;
using TaskFlow.Application.Common;

namespace TaskFlow.Infrastructure.Caching;

/// <summary>
/// Shared <see cref="ICacheBase"/> on Redis, so every API instance sees the same entries and the same
/// invalidations.
/// </summary>
/// <remarks>
/// Values are stored as JSON with an absolute expiry. Prefix removal walks the keyspace with SCAN
/// (never KEYS) on each primary. Redis failures are logged and the value is loaded from the database
/// instead: the cache can make the API faster but never take it down.
/// </remarks>
public sealed class RedisCacheBase : ICacheBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IConnectionMultiplexer _redis;
    private readonly CacheOptions _options;
    private readonly ILogger<RedisCacheBase> _logger;
    private readonly string _instance;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public RedisCacheBase(IConnectionMultiplexer redis, IOptions<CacheOptions> options, IOptions<RedisOptions> redisOptions, ILogger<RedisCacheBase> logger)
    {
        _redis = redis;
        _options = options.Value;
        _logger = logger;
        _instance = redisOptions.Value.InstanceName;
    }

    public async Task<T> GetAsync<T>(string key, Func<Task<T>> acquire, TimeSpan? lifetime = null, CancellationToken cancellationToken = default)
    {
        var redisKey = _instance + key;
        if (await TryReadAsync<T>(redisKey) is { Found: true } hit)
            return hit.Value!;

        var gate = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (await TryReadAsync<T>(redisKey) is { Found: true } second)
                return second.Value!;

            var value = await acquire();
            var ttl = lifetime ?? TimeSpan.FromMinutes(_options.DefaultMinutes);
            try
            {
                await _redis.GetDatabase().StringSetAsync(redisKey, JsonSerializer.SerializeToUtf8Bytes(value, Json), ttl);
            }
            catch (RedisException ex)
            {
                _logger.LogWarning(ex, "Could not write cache key {Key}", key);
            }

            return value;
        }
        finally
        {
            gate.Release();
            _locks.TryRemove(new KeyValuePair<string, SemaphoreSlim>(key, gate));
        }
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            await _redis.GetDatabase().KeyDeleteAsync(_instance + key);
        }
        catch (RedisException ex)
        {
            _logger.LogError(ex, "Could not remove cache key {Key}; it expires on its own", key);
        }
    }

    public async Task RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default)
    {
        var pattern = EscapePattern(_instance + prefix) + "*";
        try
        {
            var database = _redis.GetDatabase();
            foreach (var endpoint in _redis.GetEndPoints())
            {
                var server = _redis.GetServer(endpoint);
                if (!server.IsConnected || server.IsReplica)
                    continue;

                var batch = new List<RedisKey>(256);
                await foreach (var key in server.KeysAsync(database.Database, pattern, pageSize: 500).WithCancellation(cancellationToken))
                {
                    batch.Add(key);
                    if (batch.Count == 256)
                    {
                        await database.KeyDeleteAsync(batch.ToArray());
                        batch.Clear();
                    }
                }

                if (batch.Count > 0)
                    await database.KeyDeleteAsync(batch.ToArray());
            }
        }
        catch (RedisException ex)
        {
            _logger.LogError(ex, "Could not remove cache prefix {Prefix}; entries expire on their own", prefix);
        }
    }

    private async Task<(bool Found, T? Value)> TryReadAsync<T>(string redisKey)
    {
        try
        {
            var raw = await _redis.GetDatabase().StringGetAsync(redisKey);
            return raw.HasValue ? (true, JsonSerializer.Deserialize<T>((byte[])raw!, Json)) : (false, default);
        }
        catch (Exception ex) when (ex is RedisException or JsonException)
        {
            _logger.LogWarning(ex, "Cache read failed for {Key}; loading from the database", redisKey);
            return (false, default);
        }
    }

    private static string EscapePattern(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c is '*' or '?' or '[' or ']' or '\\')
                builder.Append('\\');
            builder.Append(c);
        }

        return builder.ToString();
    }
}

public sealed class RedisOptions
{
    public const string SectionName = "Redis";

    /// <summary>
    /// Prefix for every key, so several environments or test runs can share one Redis server.
    /// </summary>
    public string InstanceName { get; set; } = "taskflow:";
}
