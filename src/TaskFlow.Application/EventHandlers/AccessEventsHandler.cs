using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Caching;
using TaskFlow.Domain.Events;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Application.EventHandlers;

/// <summary>
/// Clears cached permissions whenever a membership, a team or a project grant changes. Clearing the
/// whole workspace prefix is deliberate: one team change can affect many projects, and these entries
/// are cheap to rebuild.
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
        await _realtime.ToUsersAsync([e.UserId], MembershipChanged, new { e.WorkspaceId, e.Role }, cancellationToken);
    }

    public Task Handle(TeamMembershipChangedEvent e, CancellationToken cancellationToken) =>
        _cache.RemoveByPrefixAsync(CacheKeys.AccessPrefix(e.WorkspaceId), cancellationToken);

    public Task Handle(ProjectAccessChangedEvent e, CancellationToken cancellationToken) =>
        _cache.RemoveByPrefixAsync(CacheKeys.AccessPrefix(e.WorkspaceId), cancellationToken);

    public Task Handle(UserSecurityChangedEvent e, CancellationToken cancellationToken) =>
        _cache.RemoveAsync(CacheKeys.UserStamp(e.UserId), cancellationToken);
}
