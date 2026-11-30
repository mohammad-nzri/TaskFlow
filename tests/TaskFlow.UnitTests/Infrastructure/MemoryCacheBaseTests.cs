using Microsoft.Extensions.Options;
using TaskFlow.Application.Common;
using TaskFlow.Infrastructure.Caching;

namespace TaskFlow.UnitTests.Infrastructure;

public sealed class MemoryCacheBaseTests : IDisposable
{
    private readonly MemoryCacheBase _cache = new(Options.Create(new CacheOptions()));

    [Fact]
    public async Task Acquires_once_and_serves_from_cache()
    {
        var calls = 0;
        Task<int> Acquire() => Task.FromResult(++calls);

        (await _cache.GetAsync("a", Acquire)).Should().Be(1);
        (await _cache.GetAsync("a", Acquire)).Should().Be(1);
        calls.Should().Be(1);
    }

    [Fact]
    public async Task Concurrent_misses_acquire_once()
    {
        var calls = 0;
        async Task<int> Acquire()
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(50);
            return 42;
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => _cache.GetAsync("slow", Acquire)));

        results.Should().OnlyContain(r => r == 42);
        calls.Should().Be(1);
    }

    [Fact]
    public async Task RemoveByPrefix_only_removes_matching_keys()
    {
        var ws = Guid.NewGuid();
        var other = Guid.NewGuid();
        await _cache.GetAsync($"access:{ws:N}:member:1", () => Task.FromResult(1));
        await _cache.GetAsync($"access:{ws:N}:project:2:1", () => Task.FromResult(2));
        await _cache.GetAsync($"access:{other:N}:member:1", () => Task.FromResult(3));

        await _cache.RemoveByPrefixAsync($"access:{ws:N}:");

        (await _cache.GetAsync($"access:{ws:N}:member:1", () => Task.FromResult(10))).Should().Be(10);
        (await _cache.GetAsync($"access:{ws:N}:project:2:1", () => Task.FromResult(20))).Should().Be(20);
        (await _cache.GetAsync($"access:{other:N}:member:1", () => Task.FromResult(30))).Should().Be(3);
    }

    [Fact]
    public async Task Remove_drops_a_single_key()
    {
        await _cache.GetAsync("board:x", () => Task.FromResult("old"));

        await _cache.RemoveAsync("board:x");

        (await _cache.GetAsync("board:x", () => Task.FromResult("new"))).Should().Be("new");
    }

    [Fact]
    public async Task Entries_expire_after_their_lifetime()
    {
        await _cache.GetAsync("short", () => Task.FromResult(1), TimeSpan.FromMilliseconds(50));
        await Task.Delay(150);

        (await _cache.GetAsync("short", () => Task.FromResult(2))).Should().Be(2);
    }

    [Fact]
    public async Task Failed_acquisitions_are_not_cached()
    {
        var act = () => _cache.GetAsync<int>("boom", () => throw new InvalidOperationException());
        await act.Should().ThrowAsync<InvalidOperationException>();

        (await _cache.GetAsync("boom", () => Task.FromResult(5))).Should().Be(5);
    }

    public void Dispose() => _cache.Dispose();
}
