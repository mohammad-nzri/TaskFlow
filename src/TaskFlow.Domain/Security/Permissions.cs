using TaskFlow.Domain.Enums;

namespace TaskFlow.Domain.Security;

/// <summary>
/// Workspace-level permissions. Policies in the API are named after these values.
/// </summary>
public static class WorkspacePermissions
{
    public const string Read = "workspace.read";
    public const string Manage = "workspace.manage";
    public const string Delete = "workspace.delete";
    public const string ManageMembers = "workspace.members.manage";
    public const string ManageTeams = "workspace.teams.manage";
    public const string ManageLabels = "workspace.labels.manage";
    public const string CreateProjects = "workspace.projects.create";
    public const string ReadAudit = "workspace.audit.read";

    public static IReadOnlyList<string> All { get; } =
        [Read, Manage, Delete, ManageMembers, ManageTeams, ManageLabels, CreateProjects, ReadAudit];
}

/// <summary>
/// Project-level permissions, granted through the caller's effective <see cref="ProjectRole"/>.
/// </summary>
public static class ProjectPermissions
{
    public const string Read = "project.read";
    public const string EditTasks = "project.tasks.edit";
    public const string Comment = "project.comment";
    public const string Manage = "project.manage";
}

/// <summary>
/// The single source of truth for what each role may do.
/// </summary>
public static class RolePermissions
{
    private static readonly Dictionary<WorkspaceRole, HashSet<string>> Workspace = new()
    {
        [WorkspaceRole.Viewer] = [WorkspacePermissions.Read],
        [WorkspaceRole.Member] = [WorkspacePermissions.Read, WorkspacePermissions.CreateProjects],
        [WorkspaceRole.Admin] =
        [
            WorkspacePermissions.Read,
            WorkspacePermissions.Manage,
            WorkspacePermissions.ManageMembers,
            WorkspacePermissions.ManageTeams,
            WorkspacePermissions.ManageLabels,
            WorkspacePermissions.CreateProjects,
            WorkspacePermissions.ReadAudit
        ],
        [WorkspaceRole.Owner] = [.. WorkspacePermissions.All]
    };

    private static readonly Dictionary<ProjectRole, HashSet<string>> Project = new()
    {
        [ProjectRole.Viewer] = [ProjectPermissions.Read],
        [ProjectRole.Editor] = [ProjectPermissions.Read, ProjectPermissions.EditTasks, ProjectPermissions.Comment],
        [ProjectRole.Manager] = [ProjectPermissions.Read, ProjectPermissions.EditTasks, ProjectPermissions.Comment, ProjectPermissions.Manage]
    };

    public static bool Grants(WorkspaceRole role, string permission) =>
        Workspace.TryGetValue(role, out var set) && set.Contains(permission);

    public static bool Grants(ProjectRole role, string permission) =>
        Project.TryGetValue(role, out var set) && set.Contains(permission);

    public static IReadOnlyCollection<string> For(WorkspaceRole role) => Workspace[role];

    public static IReadOnlyCollection<string> For(ProjectRole role) => Project[role];
}
