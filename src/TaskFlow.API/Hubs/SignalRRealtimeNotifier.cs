using Microsoft.AspNetCore.SignalR;
using TaskFlow.Application.Abstractions;

namespace TaskFlow.API.Hubs;

/// <summary>
/// <see cref="IRealtimeNotifier"/> on top of SignalR groups. With the Redis backplane enabled, messages
/// reach clients connected to any instance.
/// </summary>
public sealed class SignalRRealtimeNotifier : IRealtimeNotifier
{
    private readonly IHubContext<NotificationsHub> _hub;
    private readonly HubSessionGuard _guard;
    private readonly ILogger<SignalRRealtimeNotifier> _logger;

    public SignalRRealtimeNotifier(IHubContext<NotificationsHub> hub, HubSessionGuard guard, ILogger<SignalRRealtimeNotifier> logger)
    {
        _hub = hub;
        _guard = guard;
        _logger = logger;
    }

    public Task EndInvalidSessionsAsync(Guid userId, CancellationToken cancellationToken = default) =>
        _guard.EndInvalidSessionsAsync(userId, cancellationToken);

    public Task RefreshAccessAsync(Guid workspaceId, Guid? userId = null, CancellationToken cancellationToken = default) =>
        _guard.RefreshAccessAsync(workspaceId, userId, cancellationToken);

    public Task ToUsersAsync(IEnumerable<Guid> userIds, string eventName, object payload, CancellationToken cancellationToken = default)
    {
        var groups = userIds.Select(NotificationsHub.UserGroup).ToList();
        return SafeSendAsync(() => _hub.Clients.Groups(groups).SendAsync(eventName, payload, CancellationToken.None), eventName);
    }

    public Task ToProjectAsync(Guid projectId, string eventName, object payload, CancellationToken cancellationToken = default) =>
        SafeSendAsync(() => _hub.Clients.Group(NotificationsHub.ProjectGroup(projectId)).SendAsync(eventName, payload, CancellationToken.None), eventName);

    public Task ToWorkspaceAsync(Guid workspaceId, string eventName, object payload, CancellationToken cancellationToken = default) =>
        SafeSendAsync(() => _hub.Clients.Group(NotificationsHub.WorkspaceGroup(workspaceId)).SendAsync(eventName, payload, CancellationToken.None), eventName);

    /// <summary>
    /// Real-time delivery is best effort: the change is already saved and notifications are in the
    /// inbox, so a failed or slow push (for example a backplane that does not answer) must neither fail
    /// nor delay the request. The send runs in the background and failures are only logged.
    /// </summary>
    private Task SafeSendAsync(Func<Task> send, string eventName)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await send();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Real-time push of {Event} failed", eventName);
            }
        });
        return Task.CompletedTask;
    }
}
