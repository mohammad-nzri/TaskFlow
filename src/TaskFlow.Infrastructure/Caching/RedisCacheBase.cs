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
/// <para>
/// Every call is bounded by short client timeouts (<see cref="RedisOptions.TimeoutMilliseconds"/>). After a
/// failure the cache is bypassed for <see cref="RedisOptions.BreakSeconds"/>, so an outage costs one timeout,
/// not one per request. Invalidations that could not be applied in the meantime are not lost: before Redis is
/// used again, every entry under the instance prefix is dropped.
/// </para>
/// </remarks>
public sealed class RedisCacheBase : ICacheBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IConnectionMultiplexer _redis;
    private readonly CacheOptions _options;
    private readonly ILogger<RedisCacheBase> _logger;
    private readonly string _instance;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);
    private readonly TimeSpan _breakDuration;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _recovery = new(1, 1);
    private long _openUntilTicks;
    private volatile bool _stale;

    public RedisCacheBase(IConnectionMultiplexer redis, IOptions<CacheOptions> options, IOptions<RedisOptions> redisOptions, ILogger<RedisCacheBase> logger,
        TimeProvider? clock = null)
    {
        _redis = redis;
        _options = options.Value;
        _logger = logger;
        _instance = redisOptions.Value.InstanceName;
        _breakDuration = TimeSpan.FromSeconds(Math.Max(1, redisOptions.Value.BreakSeconds));
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<T> GetAsync<T>(string key, Func<Task<T>> acquire, TimeSpan? lifetime = null, CancellationToken cancellationToken = default)
    {
        var redisKey = _instance + key;
        if (!await IsUsableAsync())
            return await acquire();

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
            if (IsClosed)
            {
                try
                {
                    await _redis.GetDatabase().StringSetAsync(redisKey, JsonSerializer.SerializeToUtf8Bytes(value, Json), ttl);
                }
                catch (Exception ex) when (IsRedisFailure(ex))
                {
                    Trip(ex, "write", key);
                }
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
        if (!await IsUsableAsync())
        {
            _stale = true;
            return;
        }

        try
        {
            await _redis.GetDatabase().KeyDeleteAsync(_instance + key);
        }
        catch (Exception ex) when (IsRedisFailure(ex))
        {
            Trip(ex, "remove", key);
        }
    }

    public async Task RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default)
    {
        if (!await IsUsableAsync())
        {
            _stale = true;
            return;
        }

        try
        {
            await DeleteByPatternAsync(EscapePattern(_instance + prefix) + "*", cancellationToken);
        }
        catch (Exception ex) when (IsRedisFailure(ex))
        {
            Trip(ex, "remove prefix", prefix);
        }
    }

    private async Task DeleteByPatternAsync(string pattern, CancellationToken cancellationToken)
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

    private async Task<(bool Found, T? Value)> TryReadAsync<T>(string redisKey)
    {
        try
        {
            var raw = await _redis.GetDatabase().StringGetAsync(redisKey);
            return raw.HasValue ? (true, JsonSerializer.Deserialize<T>((byte[])raw!, Json)) : (false, default);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Cache entry {Key} could not be read; loading from the database", redisKey);
            return (false, default);
        }
        catch (Exception ex) when (IsRedisFailure(ex))
        {
            Trip(ex, "read", redisKey);
            return (false, default);
        }
    }

    private bool IsClosed => _clock.GetUtcNow().UtcTicks >= Interlocked.Read(ref _openUntilTicks);

    /// <summary>
    /// Whether Redis may be used for this call. While the breaker is open, or the client has no
    /// connection, the answer is no without touching the network. When Redis comes back after entries
    /// may have missed an invalidation, they are dropped first.
    /// </summary>
    private async Task<bool> IsUsableAsync()
    {
        if (!IsClosed)
            return false;

        if (!_redis.IsConnected)
        {
            Trip(null, "connect", _instance);
            return false;
        }

        if (!_stale)
            return true;

        await _recovery.WaitAsync();
        try
        {
            if (!_stale)
                return true;

            await DeleteByPatternAsync(EscapePattern(_instance) + "*", CancellationToken.None);
            _stale = false;
            _logger.LogInformation("Redis is reachable again; cleared cache entries that may have missed an invalidation");
            return true;
        }
        catch (Exception ex) when (IsRedisFailure(ex))
        {
            Trip(ex, "recover", _instance);
            return false;
        }
        finally
        {
            _recovery.Release();
        }
    }

    private void Trip(Exception? exception, string operation, string key)
    {
        _stale = true;
        var until = _clock.GetUtcNow().Add(_breakDuration).UtcTicks;
        var previous = Interlocked.Exchange(ref _openUntilTicks, until);
        if (previous < _clock.GetUtcNow().UtcTicks)
        {
            _logger.LogWarning(exception, "Redis {Operation} failed for {Key}; using the database without the cache for {Seconds} s",
                operation, key, _breakDuration.TotalSeconds);
        }
    }

    private static bool IsRedisFailure(Exception exception) =>
        exception is RedisException or TimeoutException or ObjectDisposedException or System.Net.Sockets.SocketException;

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

    /// <summary>
    /// Connect, synchronous and asynchronous timeout for every Redis call. Kept short: a slow cache is
    /// worse than no cache.
    /// </summary>
    public int TimeoutMilliseconds { get; set; } = 500;

    /// <summary>
    /// How long the cache is bypassed after a Redis failure before it is tried again.
    /// </summary>
    public int BreakSeconds { get; set; } = 15;

    /// <summary>
    /// Applies the timeouts to a client configuration (cache and SignalR backplane).
    /// </summary>
    public ConfigurationOptions Configure(ConfigurationOptions options)
    {
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = TimeoutMilliseconds;
        options.SyncTimeout = TimeoutMilliseconds;
        options.AsyncTimeout = TimeoutMilliseconds;
        options.ConnectRetry = 1;
        return options;
    }
}
