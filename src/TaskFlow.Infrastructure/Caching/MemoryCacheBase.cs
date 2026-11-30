using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using TaskFlow.Application.Caching;
using TaskFlow.Application.Common;

namespace TaskFlow.Infrastructure.Caching;

/// <summary>
/// In-process <see cref="ICacheBase"/>, used when Redis is not configured (development, single instance).
/// </summary>
/// <remarks>
/// Keys are tracked in a side dictionary so prefix removal does not need to enumerate the cache.
/// Concurrent misses on the same key are collapsed into one load.
/// </remarks>
public sealed class MemoryCacheBase : ICacheBase, IDisposable
{
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 20_000, CompactionPercentage = 0.2 });
    private readonly ConcurrentDictionary<string, byte> _keys = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);
    private readonly CacheOptions _options;

    public MemoryCacheBase(IOptions<CacheOptions> options)
    {
        _options = options.Value;
    }

    public int Count => _cache.Count;

    public async Task<T> GetAsync<T>(string key, Func<Task<T>> acquire, TimeSpan? lifetime = null, CancellationToken cancellationToken = default)
    {
        if (_cache.TryGetValue(key, out T? cached))
            return cached!;

        var gate = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_cache.TryGetValue(key, out cached))
                return cached!;

            var value = await acquire();
            Store(key, value, lifetime ?? TimeSpan.FromMinutes(_options.DefaultMinutes));
            return value;
        }
        finally
        {
            gate.Release();
            _locks.TryRemove(new KeyValuePair<string, SemaphoreSlim>(key, gate));
        }
    }

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        _cache.Remove(key);
        _keys.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default)
    {
        foreach (var key in _keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _cache.Remove(key);
            _keys.TryRemove(key, out _);
        }

        return Task.CompletedTask;
    }

    public void Dispose() => _cache.Dispose();

    private void Store<T>(string key, T value, TimeSpan lifetime)
    {
        if (lifetime <= TimeSpan.Zero)
            return;

        var entry = new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = lifetime, Size = 1 };
        entry.RegisterPostEvictionCallback((evictedKey, _, reason, _) =>
        {
            if (reason != EvictionReason.Replaced && evictedKey is string name && !_cache.TryGetValue(name, out _))
                _keys.TryRemove(name, out _);
        });

        _cache.Set(key, value, entry);
        if (_cache.TryGetValue(key, out _))
            _keys[key] = 0;
    }
}
