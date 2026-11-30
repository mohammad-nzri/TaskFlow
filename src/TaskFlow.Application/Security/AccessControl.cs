using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Caching;
using TaskFlow.Application.Common;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Exceptions;
using TaskFlow.Domain.Security;

namespace TaskFlow.Application.Security;

/// <summary>
/// What a user may do in one project, as resolved by <see cref="IAccessControl"/>.
/// </summary>
public sealed record ProjectAccess(Guid WorkspaceId, Guid ProjectId, WorkspaceRole WorkspaceRole, ProjectRole Role, bool IsArchived)
{
    public bool Can(string permission) => RolePermissions.Grants(Role, permission);
}

/// <summary>
/// Answers "may the current user do X here?" for workspaces and projects. Membership lookups are cached
/// and the cache is cleared by events whenever a role, team or project grant changes, so a demoted
/// user loses access on their very next request.
/// </summary>
public interface IAccessControl
{
    Task<WorkspaceRole?> GetWorkspaceRoleAsync(Guid workspaceId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the caller's role or throws: <see cref="NotFoundException"/> for non-members (the
    /// workspace's existence is not revealed) and <see cref="ForbiddenException"/> for a missing permission.
    /// </summary>
    Task<WorkspaceRole> DemandWorkspaceAsync(Guid workspaceId, string permission, CancellationToken cancellationToken = default);

    Task<ProjectAccess?> GetProjectAccessAsync(Guid workspaceId, Guid projectId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Like <see cref="DemandWorkspaceAsync"/> for a project. Write permissions on an archived project
    /// fail with <c>project_archived</c>.
    /// </summary>
    Task<ProjectAccess> DemandProjectAsync(Guid workspaceId, Guid projectId, string permission, CancellationToken cancellationToken = default);

    /// <summary>
    /// Projects of the workspace the user can see. Used to scope search across projects.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetVisibleProjectIdsAsync(Guid workspaceId, Guid userId, CancellationToken cancellationToken = default);
}

internal sealed class AccessControl : IAccessControl
{
    private readonly IAppDbContext _db;
    private readonly ICacheBase _cache;
    private readonly ICurrentUser _currentUser;
    private readonly CacheOptions _options;

    public AccessControl(IAppDbContext db, ICacheBase cache, ICurrentUser currentUser, IOptions<CacheOptions> options)
    {
        _db = db;
        _cache = cache;
        _currentUser = currentUser;
        _options = options.Value;
    }

    public async Task<WorkspaceRole?> GetWorkspaceRoleAsync(Guid workspaceId, Guid userId, CancellationToken cancellationToken = default)
    {
        var entry = await _cache.GetAsync(
            CacheKeys.Membership(workspaceId, userId),
            async () =>
            {
                var role = await _db.WorkspaceMembers.AsNoTracking()
                    .Where(m => m.WorkspaceId == workspaceId && m.UserId == userId)
                    .Select(m => (WorkspaceRole?)m.Role)
                    .FirstOrDefaultAsync(cancellationToken);
                return new MembershipEntry(role);
            },
            TimeSpan.FromMinutes(_options.AccessMinutes),
            cancellationToken);

        return entry.Role;
    }

    public async Task<WorkspaceRole> DemandWorkspaceAsync(Guid workspaceId, string permission, CancellationToken cancellationToken = default)
    {
        var userId = _currentUser.RequireUserId();
        var role = await GetWorkspaceRoleAsync(workspaceId, userId, cancellationToken)
            ?? throw new NotFoundException("Workspace", workspaceId);

        if (!RolePermissions.Grants(role, permission))
            throw new ForbiddenException();

        return role;
    }

    public async Task<ProjectAccess?> GetProjectAccessAsync(Guid workspaceId, Guid projectId, Guid userId, CancellationToken cancellationToken = default)
    {
        var workspaceRole = await GetWorkspaceRoleAsync(workspaceId, userId, cancellationToken);
        if (workspaceRole is null)
            return null;

        var entry = await _cache.GetAsync(
            CacheKeys.ProjectAccess(workspaceId, projectId, userId),
            () => LoadProjectAccessAsync(workspaceId, projectId, userId, workspaceRole.Value, cancellationToken),
            TimeSpan.FromMinutes(_options.AccessMinutes),
            cancellationToken);

        return entry.Role is { } role
            ? new ProjectAccess(workspaceId, projectId, workspaceRole.Value, role, entry.IsArchived)
            : null;
    }

    public async Task<ProjectAccess> DemandProjectAsync(Guid workspaceId, Guid projectId, string permission, CancellationToken cancellationToken = default)
    {
        var userId = _currentUser.RequireUserId();
        if (await GetWorkspaceRoleAsync(workspaceId, userId, cancellationToken) is null)
            throw new NotFoundException("Workspace", workspaceId);

        var access = await GetProjectAccessAsync(workspaceId, projectId, userId, cancellationToken)
            ?? throw new NotFoundException("Project", projectId);

        if (!access.Can(permission))
            throw new ForbiddenException();

        if (access.IsArchived && permission != ProjectPermissions.Read && permission != ProjectPermissions.Manage)
            throw new ConflictException("project_archived", "The project is archived. Restore it before making changes.");

        return access;
    }

    public async Task<IReadOnlyList<Guid>> GetVisibleProjectIdsAsync(Guid workspaceId, Guid userId, CancellationToken cancellationToken = default)
    {
        var role = await GetWorkspaceRoleAsync(workspaceId, userId, cancellationToken);
        if (role is null)
            return [];

        var projects = _db.Projects.AsNoTracking().Where(p => p.WorkspaceId == workspaceId);
        if (role >= WorkspaceRole.Admin)
            return await projects.Select(p => p.Id).ToListAsync(cancellationToken);

        var teamIds = _db.TeamMembers.Where(t => t.WorkspaceId == workspaceId && t.UserId == userId).Select(t => t.TeamId);

        return await projects
            .Where(p => p.Visibility == ProjectVisibility.Workspace
                || _db.ProjectMembers.Any(m => m.ProjectId == p.Id && m.UserId == userId)
                || _db.ProjectTeams.Any(t => t.ProjectId == p.Id && teamIds.Contains(t.TeamId)))
            .Select(p => p.Id)
            .ToListAsync(cancellationToken);
    }

    private async Task<ProjectAccessEntry> LoadProjectAccessAsync(Guid workspaceId, Guid projectId, Guid userId, WorkspaceRole workspaceRole, CancellationToken cancellationToken)
    {
        var project = await _db.Projects.AsNoTracking()
            .Where(p => p.Id == projectId && p.WorkspaceId == workspaceId)
            .Select(p => new { p.Visibility, p.IsArchived })
            .FirstOrDefaultAsync(cancellationToken);

        if (project is null)
            return new ProjectAccessEntry(null, false);

        var direct = await _db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.UserId == userId)
            .Select(m => (ProjectRole?)m.Role)
            .FirstOrDefaultAsync(cancellationToken);

        var teamRoles = await _db.ProjectTeams.AsNoTracking()
            .Where(t => t.ProjectId == projectId
                && _db.TeamMembers.Any(m => m.TeamId == t.TeamId && m.UserId == userId))
            .Select(t => t.Role)
            .ToListAsync(cancellationToken);

        var role = ProjectAccessEvaluator.Evaluate(workspaceRole, project.Visibility, direct, teamRoles);
        return new ProjectAccessEntry(role, project.IsArchived);
    }

    internal sealed record MembershipEntry(WorkspaceRole? Role);

    internal sealed record ProjectAccessEntry(ProjectRole? Role, bool IsArchived);
}

/// <summary>
/// Convenience for handlers that only need to know who the user is in a workspace.
/// </summary>
public static class AccessControlExtensions
{
    public static Task<WorkspaceRole> DemandMemberAsync(this IAccessControl access, Guid workspaceId, CancellationToken cancellationToken = default) =>
        access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.Read, cancellationToken);
}
