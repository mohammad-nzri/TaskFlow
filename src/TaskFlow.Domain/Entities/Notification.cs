using TaskFlow.Domain.Common;
using TaskFlow.Domain.Enums;

namespace TaskFlow.Domain.Entities;

/// <summary>
/// A message for one user. Stored first, then pushed over SignalR, so users who were offline still find
/// it in their inbox.
/// </summary>
public sealed class Notification : BaseEntity
{
    private Notification()
    {
    }

    public Notification(Guid userId, Guid? workspaceId, NotificationType type, string title, string? body, DateTimeOffset createdAt, Guid? projectId = null, Guid? taskId = null)
    {
        UserId = userId;
        WorkspaceId = workspaceId;
        Type = type;
        Title = title;
        Body = body;
        CreatedAt = createdAt;
        ProjectId = projectId;
        TaskId = taskId;
    }

    public Guid UserId { get; private set; }

    public Guid? WorkspaceId { get; private set; }

    public Guid? ProjectId { get; private set; }

    public Guid? TaskId { get; private set; }

    public NotificationType Type { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string? Body { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ReadAt { get; private set; }

    public bool IsRead => ReadAt is not null;

    public void MarkRead(DateTimeOffset now) => ReadAt ??= now;
}
