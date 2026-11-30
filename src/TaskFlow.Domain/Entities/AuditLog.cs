using TaskFlow.Domain.Common;
using TaskFlow.Domain.Enums;

namespace TaskFlow.Domain.Entities;

/// <summary>
/// Who changed what and when, with the values before and after. Rows are produced by the persistence
/// layer for every <see cref="IAuditable"/> entity and are never updated.
/// </summary>
public sealed class AuditLog : BaseEntity
{
    private AuditLog()
    {
    }

    public AuditLog(Guid? workspaceId, Guid? userId, string entityType, Guid entityId, AuditAction action, string changes, DateTimeOffset createdAt, string? correlationId, string? ipAddress)
    {
        WorkspaceId = workspaceId;
        UserId = userId;
        EntityType = entityType;
        EntityId = entityId;
        Action = action;
        Changes = changes;
        CreatedAt = createdAt;
        CorrelationId = correlationId;
        IpAddress = ipAddress;
    }

    public Guid? WorkspaceId { get; private set; }

    public Guid? UserId { get; private set; }

    public string EntityType { get; private set; } = string.Empty;

    public Guid EntityId { get; private set; }

    public AuditAction Action { get; private set; }

    /// <summary>
    /// JSON object of <c>{ "Property": { "old": ..., "new": ... } }</c>. Secrets are masked.
    /// </summary>
    public string Changes { get; private set; } = "{}";

    public string? CorrelationId { get; private set; }

    public string? IpAddress { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
}
