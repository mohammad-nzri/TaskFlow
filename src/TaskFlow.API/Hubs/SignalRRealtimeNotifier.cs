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
    private readonly ILogger<SignalRRealtimeNotifier> _logger;

    public SignalRRealtimeNotifier(IHubContext<NotificationsHub> hub, ILogger<SignalRRealtimeNotifier> logger)
    {
        _hub = hub;
        _logger = logger;
    }

    public Task ToUsersAsync(IEnumerable<Guid> userIds, string eventName, object payload, CancellationToken cancellationToken = default) =>
        SafeSendAsync(() => _hub.Clients.Groups(userIds.Select(NotificationsHub.UserGroup).ToList()).SendAsync(eventName, payload, cancellationToken), eventName);

    public Task ToProjectAsync(Guid projectId, string eventName, object payload, CancellationToken cancellationToken = default) =>
        SafeSendAsync(() => _hub.Clients.Group(NotificationsHub.ProjectGroup(projectId)).SendAsync(eventName, payload, cancellationToken), eventName);

    public Task ToWorkspaceAsync(Guid workspaceId, string eventName, object payload, CancellationToken cancellationToken = default) =>
        SafeSendAsync(() => _hub.Clients.Group(NotificationsHub.WorkspaceGroup(workspaceId)).SendAsync(eventName, payload, cancellationToken), eventName);

    /// <summary>
    /// Real-time delivery is best effort: the change is already saved and notifications are in the
    /// inbox, so a failed push must not fail the request.
    /// </summary>
    private async Task SafeSendAsync(Func<Task> send, string eventName)
    {
        try
        {
            await send();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Real-time push of {Event} failed", eventName);
        }
    }
}
