using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using TaskFlow.API.Extensions;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Security;

namespace TaskFlow.API.Security;

/// <summary>
/// Resolves the caller's workspace role (cached, invalidated on every membership change) and checks it
/// against the requirement.
/// </summary>
public sealed class WorkspacePermissionHandler : AuthorizationHandler<WorkspacePermissionRequirement>
{
    public const string NotAMember = "not_a_member";

    private readonly IAccessControl _access;
    private readonly ICurrentUser _currentUser;
    private readonly IHttpContextAccessor _http;

    public WorkspacePermissionHandler(IAccessControl access, ICurrentUser currentUser, IHttpContextAccessor http)
    {
        _access = access;
        _currentUser = currentUser;
        _http = http;
    }

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, WorkspacePermissionRequirement requirement)
    {
        var httpContext = _http.HttpContext;
        if (_currentUser.UserId is not { } userId
            || httpContext?.GetRouteValue("workspaceId") is not string raw
            || !Guid.TryParse(raw, out var workspaceId))
        {
            context.Fail();
            return;
        }

        var role = await _access.GetWorkspaceRoleAsync(workspaceId, userId, httpContext.RequestAborted);
        if (role is null)
        {
            context.Fail(new AuthorizationFailureReason(this, NotAMember));
            return;
        }

        if (RolePermissions.Grants(role.Value, requirement.Permission))
            context.Succeed(requirement);
        else
            context.Fail(new AuthorizationFailureReason(this, requirement.Permission));
    }
}

/// <summary>
/// Answers 404 instead of 403 when the caller is not a member of the workspace, so workspace ids
/// cannot be probed. Other failures keep the default 401/403 problem responses.
/// </summary>
public sealed class WorkspaceAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure?.FailureReasons.Any(r => r.Message == WorkspacePermissionHandler.NotAMember) == true)
        {
            await ProblemResponses.WriteAsync(context, ProblemResponses.Create(context, StatusCodes.Status404NotFound,
                $"Workspace '{context.GetRouteValue("workspaceId")}' was not found.", "not_found"));
            return;
        }

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
