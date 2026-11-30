using TaskFlow.Domain.Common;
using TaskFlow.Domain.Enums;

namespace TaskFlow.Domain.Entities;

/// <summary>
/// A user-facing line in a task or project history ("Sara moved WEB-12 to Review"). Written in the same
/// save as the change it describes. Not to be confused with <see cref="AuditLog"/>, which is the
/// complete technical record for administrators.
/// </summary>
public sealed class ActivityEntry : BaseEntity, IWorkspaceScoped
{
    private ActivityEntry()
    {
    }

    public ActivityEntry(Guid workspaceId, Guid projectId, Guid? taskId, Guid actorId, ActivityType type, DateTimeOffset createdAt, IDictionary<string, string?>? data = null)
    {
        WorkspaceId = workspaceId;
        ProjectId = projectId;
        TaskId = taskId;
        ActorId = actorId;
        Type = type;
        CreatedAt = createdAt;
        Data = data is null ? new Dictionary<string, string?>() : new Dictionary<string, string?>(data);
    }

    public Guid WorkspaceId { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid? TaskId { get; private set; }

    public Guid ActorId { get; private set; }

    public ActivityType Type { get; private set; }

    public Dictionary<string, string?> Data { get; private set; } = [];

    public DateTimeOffset CreatedAt { get; private set; }
}
