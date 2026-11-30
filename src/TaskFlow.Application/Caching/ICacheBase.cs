namespace TaskFlow.Application.Caching;

/// <summary>
/// Read-through cache shared by every instance when Redis is configured, or per process otherwise.
/// </summary>
public interface ICacheBase
{
    Task<T> GetAsync<T>(string key, Func<Task<T>> acquire, TimeSpan? lifetime = null, CancellationToken cancellationToken = default);

    Task RemoveAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes every key that starts with <paramref name="prefix"/>.
    /// </summary>
    Task RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default);
}
