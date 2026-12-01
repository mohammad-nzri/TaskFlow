using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Security;
using TaskFlow.Infrastructure.Identity;

namespace TaskFlow.API.Hubs;

/// <summary>
/// Real-time channel for the web client. Every connection joins its user group automatically;
/// workspace and project groups are joined explicitly and only after an access check.
/// </summary>
/// <remarks>
/// Server events: <c>notification</c>, <c>boardChanged</c>, <c>projectChanged</c>, <c>membershipChanged</c>,
/// <c>sessionEnded</c>. Group membership follows access: losing access to a workspace or project takes the
/// connection out of its groups, and a session that is no longer valid is closed (see <see cref="HubSessionGuard"/>).
/// </remarks>
[Authorize]
public sealed class NotificationsHub : Hub
{
    private readonly IAccessControl _access;
    private readonly HubConnectionRegistry _registry;

    public NotificationsHub(IAccessControl access, HubConnectionRegistry registry)
    {
        _access = access;
        _registry = registry;
    }

    public static string UserGroup(Guid userId) => $"user:{userId:N}";

    public static string WorkspaceGroup(Guid workspaceId) => $"workspace:{workspaceId:N}";

    public static string ProjectGroup(Guid projectId) => $"project:{projectId:N}";

    public override async Task OnConnectedAsync()
    {
        if (CurrentUserId() is { } userId)
        {
            _registry.Add(new HubConnectionEntry(Context, userId, Context.User?.FindFirstValue(JwtTokenService.SecurityStampClaim),
                Context.User?.IsInRole(JwtTokenService.SystemAdminRole) == true));
            await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId));
        }

        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        _registry.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    public async Task JoinWorkspace(Guid workspaceId)
    {
        var userId = CurrentUserId() ?? throw new HubException("Sign in to continue.");
        if (await _access.GetWorkspaceRoleAsync(workspaceId, userId) is null)
            throw new HubException("Workspace not found.");

        _registry.Find(Context.ConnectionId)?.Workspaces.TryAdd(workspaceId, 0);
        await Groups.AddToGroupAsync(Context.ConnectionId, WorkspaceGroup(workspaceId));
    }

    public async Task LeaveWorkspace(Guid workspaceId)
    {
        _registry.Find(Context.ConnectionId)?.Workspaces.TryRemove(workspaceId, out _);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, WorkspaceGroup(workspaceId));
    }

    public async Task JoinProject(Guid workspaceId, Guid projectId)
    {
        var userId = CurrentUserId() ?? throw new HubException("Sign in to continue.");
        var access = await _access.GetProjectAccessAsync(workspaceId, projectId, userId);
        if (access is null || !access.Can(ProjectPermissions.Read))
            throw new HubException("Project not found.");

        if (_registry.Find(Context.ConnectionId) is { } connection)
            connection.Projects[projectId] = workspaceId;
        await Groups.AddToGroupAsync(Context.ConnectionId, ProjectGroup(projectId));
    }

    public async Task LeaveProject(Guid projectId)
    {
        _registry.Find(Context.ConnectionId)?.Projects.TryRemove(projectId, out _);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, ProjectGroup(projectId));
    }

    // Hub calls arrive on long-lived (or, with long polling, unrelated) HTTP requests, so the identity
    // comes from the connection rather than the current request.
    private Guid? CurrentUserId() =>
        Guid.TryParse(Context.User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? Context.User?.FindFirstValue("sub"), out var id) ? id : null;
}
