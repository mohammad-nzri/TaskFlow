using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Caching;
using TaskFlow.Domain.Events;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Application.EventHandlers;

/// <summary>
/// Keeps boards fresh: drops the cached board first, then tells connected clients to reload it. The
/// order matters; a client that reloads straight away must not get the stale cached copy.
/// </summary>
internal sealed class BoardEventsHandler :
    INotificationHandler<TaskCreatedEvent>,
    INotificationHandler<TaskUpdatedEvent>,
    INotificationHandler<TaskMovedEvent>,
    INotificationHandler<TaskAssignedEvent>,
    INotificationHandler<TaskDeletedEvent>,
    INotificationHandler<CommentAddedEvent>,
    INotificationHandler<BoardChangedEvent>,
    INotificationHandler<ProjectChangedEvent>,
    INotificationHandler<LabelsChangedEvent>
{
    public const string BoardChanged = "boardChanged";
    public const string ProjectChanged = "projectChanged";

    private readonly ICacheBase _cache;
    private readonly IRealtimeNotifier _realtime;

    public BoardEventsHandler(ICacheBase cache, IRealtimeNotifier realtime)
    {
        _cache = cache;
        _realtime = realtime;
    }

    public Task Handle(TaskCreatedEvent e, CancellationToken cancellationToken) =>
        RefreshAsync(e.WorkspaceId, e.ProjectId, e.TaskId, "created", e.ActorId, cancellationToken);

    public Task Handle(TaskUpdatedEvent e, CancellationToken cancellationToken) =>
        RefreshAsync(e.WorkspaceId, e.ProjectId, e.TaskId, "updated", e.ActorId, cancellationToken);

    public Task Handle(TaskMovedEvent e, CancellationToken cancellationToken) =>
        RefreshAsync(e.WorkspaceId, e.ProjectId, e.TaskId, "moved", e.ActorId, cancellationToken);

    public Task Handle(TaskAssignedEvent e, CancellationToken cancellationToken) =>
        RefreshAsync(e.WorkspaceId, e.ProjectId, e.TaskId, "assigned", e.ActorId, cancellationToken);

    public Task Handle(TaskDeletedEvent e, CancellationToken cancellationToken) =>
        RefreshAsync(e.WorkspaceId, e.ProjectId, e.TaskId, "deleted", e.ActorId, cancellationToken);

    public Task Handle(CommentAddedEvent e, CancellationToken cancellationToken) =>
        RefreshAsync(e.WorkspaceId, e.ProjectId, e.TaskId, "commented", e.AuthorId, cancellationToken);

    public Task Handle(BoardChangedEvent e, CancellationToken cancellationToken) =>
        RefreshAsync(e.WorkspaceId, e.ProjectId, null, "board", null, cancellationToken);

    public async Task Handle(ProjectChangedEvent e, CancellationToken cancellationToken)
    {
        await _cache.RemoveAsync(CacheKeys.Board(e.WorkspaceId, e.ProjectId), cancellationToken);
        await _realtime.ToWorkspaceAsync(e.WorkspaceId, ProjectChanged, new { e.WorkspaceId, e.ProjectId }, cancellationToken);
    }

    public async Task Handle(LabelsChangedEvent e, CancellationToken cancellationToken)
    {
        // Cards embed label names and colours, so every board of the workspace may be stale.
        await _cache.RemoveAsync(CacheKeys.Labels(e.WorkspaceId), cancellationToken);
        await _cache.RemoveByPrefixAsync(CacheKeys.BoardPrefix(e.WorkspaceId), cancellationToken);
    }

    private async Task RefreshAsync(Guid workspaceId, Guid projectId, Guid? taskId, string kind, Guid? actorId, CancellationToken cancellationToken)
    {
        await _cache.RemoveAsync(CacheKeys.Board(workspaceId, projectId), cancellationToken);
        await _realtime.ToProjectAsync(projectId, BoardChanged, new { projectId, taskId, kind, actorId }, cancellationToken);
    }
}
