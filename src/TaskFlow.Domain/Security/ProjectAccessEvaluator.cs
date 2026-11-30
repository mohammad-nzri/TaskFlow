using TaskFlow.Domain.Enums;

namespace TaskFlow.Domain.Security;

/// <summary>
/// Works out a user's effective role in a project from their workspace role, the project's visibility
/// and any grants made to them directly or through teams.
/// </summary>
public static class ProjectAccessEvaluator
{
    /// <returns>The effective role, or <c>null</c> when the project is not visible to the user at all.</returns>
    public static ProjectRole? Evaluate(
        WorkspaceRole workspaceRole,
        ProjectVisibility visibility,
        ProjectRole? directGrant,
        IEnumerable<ProjectRole> teamGrants)
    {
        // Workspace admins manage every project, private ones included.
        if (workspaceRole >= WorkspaceRole.Admin)
            return ProjectRole.Manager;

        ProjectRole? granted = directGrant;
        foreach (var teamRole in teamGrants)
        {
            if (granted is null || teamRole > granted)
                granted = teamRole;
        }

        ProjectRole? baseline = visibility == ProjectVisibility.Workspace
            ? workspaceRole == WorkspaceRole.Viewer ? ProjectRole.Viewer : ProjectRole.Editor
            : null;

        var effective = Max(granted, baseline);

        // A workspace viewer stays read-only whatever the project says.
        if (effective is not null && workspaceRole == WorkspaceRole.Viewer)
            return ProjectRole.Viewer;

        return effective;
    }

    private static ProjectRole? Max(ProjectRole? left, ProjectRole? right)
    {
        if (left is null)
            return right;
        if (right is null)
            return left;
        return left > right ? left : right;
    }
}
