using TaskFlow.Domain.Common;

namespace TaskFlow.Domain.Entities;

/// <summary>
/// Remembers the result of a create request sent with an <c>Idempotency-Key</c> header. The pair
/// <c>(UserId, Scope, Key)</c> is unique; the first request to insert it does the work, every other
/// request with the same key returns the stored result.
/// </summary>
public sealed class IdempotencyRecord : BaseEntity
{
    private IdempotencyRecord()
    {
    }

    public IdempotencyRecord(Guid userId, string scope, string key, string requestHash, DateTimeOffset createdAt)
    {
        UserId = userId;
        Scope = scope;
        Key = key;
        RequestHash = requestHash;
        CreatedAt = createdAt;
    }

    public Guid UserId { get; private set; }

    public string Scope { get; private set; } = string.Empty;

    public string Key { get; private set; } = string.Empty;

    public string RequestHash { get; private set; } = string.Empty;

    public Guid? ResourceId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public void Complete(Guid resourceId) => ResourceId = resourceId;
}
