using Microsoft.AspNetCore.Authorization;

namespace TaskFlow.API.Security;

/// <summary>
/// Requires the caller to hold <paramref name="permission"/> in the workspace named by the
/// <c>workspaceId</c> route value. Works as a policy without registering one per permission.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class WorkspacePermissionAttribute(string permission) : AuthorizeAttribute, IAuthorizationRequirementData
{
    public string Permission { get; } = permission;

    public IEnumerable<IAuthorizationRequirement> GetRequirements() => [new WorkspacePermissionRequirement(Permission)];
}

public sealed record WorkspacePermissionRequirement(string Permission) : IAuthorizationRequirement;
