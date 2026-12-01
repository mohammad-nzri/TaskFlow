using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Caching;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Events;
using TaskFlow.Domain.Security;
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
    private readonly IAppDbContext _db;

    public BoardEventsHandler(ICacheBase cache, IRealtimeNotifier realtime, IAppDbContext db)
    {
        _cache = cache;
        _realtime = realtime;
        _db = db;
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
        var payload = new { e.WorkspaceId, e.ProjectId };

        var visibility = await _db.Projects.AsNoTracking()
            .Where(p => p.Id == e.ProjectId && p.WorkspaceId == e.WorkspaceId)
            .Select(p => (ProjectVisibility?)p.Visibility)
            .FirstOrDefaultAsync(cancellationToken);
        if (visibility is null)
            return;

        if (visibility == ProjectVisibility.Workspace)
        {
            await _realtime.ToWorkspaceAsync(e.WorkspaceId, ProjectChanged, payload, cancellationToken);
            return;
        }

        // A private project's existence is itself private: only people with access hear about it.
        // Access is worked out from the database rather than the access cache, which may still hold
        // entries from before a visibility change.
        var members = await _db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.WorkspaceId == e.WorkspaceId)
            .Select(m => new { m.UserId, m.Role })
            .ToListAsync(cancellationToken);
        var direct = await _db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == e.ProjectId)
            .ToDictionaryAsync(m => m.UserId, m => m.Role, cancellationToken);
        var teamRoles = (await (
                from grant in _db.ProjectTeams.AsNoTracking()
                where grant.ProjectId == e.ProjectId
                join member in _db.TeamMembers.AsNoTracking() on grant.TeamId equals member.TeamId
                select new { member.UserId, grant.Role })
            .ToListAsync(cancellationToken))
            .ToLookup(x => x.UserId, x => x.Role);

        var recipients = members
            .Where(m => ProjectAccessEvaluator.Evaluate(
                m.Role, visibility.Value, direct.TryGetValue(m.UserId, out var role) ? role : (ProjectRole?)null, teamRoles[m.UserId].ToList()) is not null)
            .Select(m => m.UserId)
            .ToList();

        if (recipients.Count > 0)
            await _realtime.ToUsersAsync(recipients, ProjectChanged, payload, cancellationToken);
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
