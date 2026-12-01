using Microsoft.AspNetCore.SignalR;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Security;
using TaskFlow.Infrastructure.Identity;

namespace TaskFlow.API.Hubs;

/// <summary>
/// Keeps open hub connections in line with the current security state. A connection whose token is no
/// longer valid (password change, "sign out everywhere", deactivated account) is closed; a connection
/// that lost access to a workspace or project is taken out of its groups, so it stops receiving live
/// updates the moment the change is saved.
/// </summary>
public sealed class HubSessionGuard
{
    public const string SessionEnded = "sessionEnded";

    private readonly HubConnectionRegistry _registry;
    private readonly IHubContext<NotificationsHub> _hub;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<HubSessionGuard> _logger;

    public HubSessionGuard(HubConnectionRegistry registry, IHubContext<NotificationsHub> hub, IServiceScopeFactory scopes, ILogger<HubSessionGuard> logger)
    {
        _registry = registry;
        _hub = hub;
        _scopes = scopes;
        _logger = logger;
    }

    /// <summary>
    /// Closes the connection if the token it was opened with is no longer valid.
    /// </summary>
    public async Task<bool> EnsureSessionAsync(HubConnectionEntry connection, IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var validator = services.GetRequiredService<SecurityStampValidator>();
        if (await validator.IsValidAsync(connection.UserId, connection.Stamp, connection.ClaimsSystemAdmin, cancellationToken))
            return true;

        await EndAsync(connection);
        return false;
    }

    public async Task EndInvalidSessionsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var connections = _registry.ForUser(userId);
        if (connections.Count == 0)
            return;

        await using var scope = _scopes.CreateAsyncScope();
        foreach (var connection in connections)
            await EnsureSessionAsync(connection, scope.ServiceProvider, cancellationToken);
    }

    public async Task RefreshAccessAsync(Guid workspaceId, Guid? userId, CancellationToken cancellationToken = default)
    {
        var connections = _registry.InWorkspace(workspaceId, userId);
        if (connections.Count == 0)
            return;

        await using var scope = _scopes.CreateAsyncScope();
        foreach (var connection in connections)
            await RefreshAccessAsync(connection, scope.ServiceProvider, cancellationToken);
    }

    /// <summary>
    /// Re-checks every connection on this instance. Covers changes made through another instance and
    /// anything an event could not reach.
    /// </summary>
    public async Task SweepAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = _scopes.CreateAsyncScope();
        foreach (var connection in _registry.All())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await EnsureSessionAsync(connection, scope.ServiceProvider, cancellationToken))
                await RefreshAccessAsync(connection, scope.ServiceProvider, cancellationToken);
        }
    }

    private async Task RefreshAccessAsync(HubConnectionEntry connection, IServiceProvider services, CancellationToken cancellationToken)
    {
        var access = services.GetRequiredService<IAccessControl>();

        foreach (var workspaceId in connection.Workspaces.Keys)
        {
            if (await access.GetWorkspaceRoleAsync(workspaceId, connection.UserId, cancellationToken) is not null)
                continue;

            connection.Workspaces.TryRemove(workspaceId, out _);
            await _hub.Groups.RemoveFromGroupAsync(connection.ConnectionId, NotificationsHub.WorkspaceGroup(workspaceId), CancellationToken.None);
        }

        foreach (var (projectId, workspaceId) in connection.Projects)
        {
            var projectAccess = await access.GetProjectAccessAsync(workspaceId, projectId, connection.UserId, cancellationToken);
            if (projectAccess is not null && projectAccess.Can(ProjectPermissions.Read))
                continue;

            connection.Projects.TryRemove(projectId, out _);
            await _hub.Groups.RemoveFromGroupAsync(connection.ConnectionId, NotificationsHub.ProjectGroup(projectId), CancellationToken.None);
        }
    }

    private async Task EndAsync(HubConnectionEntry connection)
    {
        _registry.Remove(connection.ConnectionId);
        try
        {
            await _hub.Clients.Client(connection.ConnectionId).SendAsync(SessionEnded, new { reason = "The session is no longer valid. Sign in again." }, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not tell connection {ConnectionId} that its session ended", connection.ConnectionId);
        }

        connection.Context.Abort();
        _logger.LogInformation("Closed hub connection {ConnectionId} of user {UserId}: the session is no longer valid", connection.ConnectionId, connection.UserId);
    }
}

/// <summary>
/// Checks the session before every hub method call.
/// </summary>
public sealed class SessionValidationHubFilter : IHubFilter
{
    private readonly HubConnectionRegistry _registry;
    private readonly HubSessionGuard _guard;

    public SessionValidationHubFilter(HubConnectionRegistry registry, HubSessionGuard guard)
    {
        _registry = registry;
        _guard = guard;
    }

    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        var connection = _registry.Find(invocationContext.Context.ConnectionId);
        if (connection is null || !await _guard.EnsureSessionAsync(connection, invocationContext.ServiceProvider, invocationContext.Context.ConnectionAborted))
            throw new HubException("The session is no longer valid. Sign in again.");

        return await next(invocationContext);
    }
}

/// <summary>
/// Periodically re-checks open connections (<c>Realtime:RevalidateSeconds</c>, 30 by default).
/// </summary>
public sealed class HubSessionSweeper : BackgroundService
{
    private readonly HubSessionGuard _guard;
    private readonly TimeSpan _interval;
    private readonly ILogger<HubSessionSweeper> _logger;

    public HubSessionSweeper(HubSessionGuard guard, IConfiguration configuration, ILogger<HubSessionSweeper> logger)
    {
        _guard = guard;
        _interval = TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Realtime:RevalidateSeconds", 30)));
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await _guard.SweepAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Re-checking hub connections failed");
            }
        }
    }
}
