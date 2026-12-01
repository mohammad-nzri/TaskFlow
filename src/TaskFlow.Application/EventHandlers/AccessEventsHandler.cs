using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Caching;
using TaskFlow.Domain.Events;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Application.EventHandlers;

/// <summary>
/// Clears cached permissions whenever a membership, a team or a project grant changes. Clearing the
/// whole workspace prefix is deliberate: one team change can affect many projects, and these entries
/// are cheap to rebuild. Then open real-time connections are brought in line: groups the user can no
/// longer see are left, and sessions that are no longer valid are closed.
/// </summary>
internal sealed class AccessEventsHandler :
    INotificationHandler<MembershipChangedEvent>,
    INotificationHandler<TeamMembershipChangedEvent>,
    INotificationHandler<ProjectAccessChangedEvent>,
    INotificationHandler<UserSecurityChangedEvent>
{
    public const string MembershipChanged = "membershipChanged";

    private readonly ICacheBase _cache;
    private readonly IRealtimeNotifier _realtime;

    public AccessEventsHandler(ICacheBase cache, IRealtimeNotifier realtime)
    {
        _cache = cache;
        _realtime = realtime;
    }

    public async Task Handle(MembershipChangedEvent e, CancellationToken cancellationToken)
    {
        await _cache.RemoveByPrefixAsync(CacheKeys.AccessPrefix(e.WorkspaceId), cancellationToken);
        await _realtime.RefreshAccessAsync(e.WorkspaceId, e.UserId, cancellationToken);
        await _realtime.ToUsersAsync([e.UserId], MembershipChanged, new { e.WorkspaceId, e.Role }, cancellationToken);
    }

    public async Task Handle(TeamMembershipChangedEvent e, CancellationToken cancellationToken)
    {
        await _cache.RemoveByPrefixAsync(CacheKeys.AccessPrefix(e.WorkspaceId), cancellationToken);
        await _realtime.RefreshAccessAsync(e.WorkspaceId, null, cancellationToken);
    }

    public async Task Handle(ProjectAccessChangedEvent e, CancellationToken cancellationToken)
    {
        await _cache.RemoveByPrefixAsync(CacheKeys.AccessPrefix(e.WorkspaceId), cancellationToken);
        await _realtime.RefreshAccessAsync(e.WorkspaceId, null, cancellationToken);
    }

    public async Task Handle(UserSecurityChangedEvent e, CancellationToken cancellationToken)
    {
        await _cache.RemoveAsync(CacheKeys.UserStamp(e.UserId), cancellationToken);
        await _realtime.EndInvalidSessionsAsync(e.UserId, cancellationToken);
    }
}
