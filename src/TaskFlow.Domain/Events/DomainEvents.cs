using TaskFlow.Domain.Enums;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Domain.Events;

public sealed record TaskCreatedEvent(Guid WorkspaceId, Guid ProjectId, Guid TaskId, Guid ActorId, Guid? AssigneeId) : INotification;

public sealed record TaskUpdatedEvent(Guid WorkspaceId, Guid ProjectId, Guid TaskId, Guid ActorId, IReadOnlyList<string> ChangedFields) : INotification;

public sealed record TaskMovedEvent(Guid WorkspaceId, Guid ProjectId, Guid TaskId, Guid ActorId, Guid FromColumnId, Guid ToColumnId) : INotification;

public sealed record TaskAssignedEvent(Guid WorkspaceId, Guid ProjectId, Guid TaskId, Guid ActorId, Guid? PreviousAssigneeId, Guid? AssigneeId) : INotification;

public sealed record TaskDeletedEvent(Guid WorkspaceId, Guid ProjectId, Guid TaskId, Guid ActorId) : INotification;

public sealed record CommentAddedEvent(Guid WorkspaceId, Guid ProjectId, Guid TaskId, Guid CommentId, Guid AuthorId) : INotification;

public sealed record BoardChangedEvent(Guid WorkspaceId, Guid ProjectId) : INotification;

public sealed record ProjectChangedEvent(Guid WorkspaceId, Guid ProjectId) : INotification;

public sealed record ProjectAccessChangedEvent(Guid WorkspaceId, Guid ProjectId) : INotification;

public sealed record MembershipChangedEvent(Guid WorkspaceId, Guid UserId, WorkspaceRole? Role) : INotification;

public sealed record TeamMembershipChangedEvent(Guid WorkspaceId, Guid TeamId) : INotification;

public sealed record LabelsChangedEvent(Guid WorkspaceId) : INotification;

public sealed record UserSecurityChangedEvent(Guid UserId) : INotification;
