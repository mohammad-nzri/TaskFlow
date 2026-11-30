using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskFlow.API.Security;
using TaskFlow.Application.Features.Workspaces;
using TaskFlow.Domain.Security;

namespace TaskFlow.API.Controllers;

/// <summary>
/// Workspaces (tenants), their members and invitations.
/// </summary>
[Route("api/workspaces")]
[Authorize]
public sealed class WorkspacesController : ApiControllerBase
{
    private readonly IWorkspaceService _workspaces;

    public WorkspacesController(IWorkspaceService workspaces)
    {
        _workspaces = workspaces;
    }

    /// <summary>
    /// Workspaces the caller belongs to, with the caller's role and permissions in each.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<WorkspaceDto>), StatusCodes.Status200OK)]
    public Task<IReadOnlyList<WorkspaceDto>> List(CancellationToken cancellationToken) => _workspaces.ListMineAsync(cancellationToken);

    /// <summary>
    /// Creates a workspace; the caller becomes its owner.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(WorkspaceDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<WorkspaceDto>> Create(CreateWorkspaceRequest request, CancellationToken cancellationToken)
    {
        var workspace = await _workspaces.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { workspaceId = workspace.Id }, workspace);
    }

    /// <summary>
    /// Returns one workspace. Non-members get 404.
    /// </summary>
    [HttpGet("{workspaceId:guid}")]
    [WorkspacePermission(WorkspacePermissions.Read)]
    [ProducesResponseType(typeof(WorkspaceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<WorkspaceDto> Get(Guid workspaceId, CancellationToken cancellationToken) => _workspaces.GetAsync(workspaceId, cancellationToken);

    /// <summary>
    /// Renames the workspace or changes its description. Admins and owners.
    /// </summary>
    [HttpPut("{workspaceId:guid}")]
    [WorkspacePermission(WorkspacePermissions.Manage)]
    [ProducesResponseType(typeof(WorkspaceDto), StatusCodes.Status200OK)]
    public Task<WorkspaceDto> Update(Guid workspaceId, UpdateWorkspaceRequest request, CancellationToken cancellationToken) =>
        _workspaces.UpdateAsync(workspaceId, request, cancellationToken);

    /// <summary>
    /// Deletes the workspace and everything in it. Owners only.
    /// </summary>
    [HttpDelete("{workspaceId:guid}")]
    [WorkspacePermission(WorkspacePermissions.Delete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid workspaceId, CancellationToken cancellationToken)
    {
        await _workspaces.DeleteAsync(workspaceId, cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Members of the workspace, highest role first.
    /// </summary>
    [HttpGet("{workspaceId:guid}/members")]
    [WorkspacePermission(WorkspacePermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<MemberDto>), StatusCodes.Status200OK)]
    public Task<IReadOnlyList<MemberDto>> Members(Guid workspaceId, [FromQuery] string? search, CancellationToken cancellationToken) =>
        _workspaces.ListMembersAsync(workspaceId, search, cancellationToken);

    /// <summary>
    /// Changes a member's role.
    /// </summary>
    /// <remarks>
    /// Only owners grant or remove ownership, admins cannot change other admins, and the last owner
    /// cannot be demoted (409 <c>last_owner</c>). The change applies to the member's next request.
    /// </remarks>
    [HttpPut("{workspaceId:guid}/members/{userId:guid}")]
    [WorkspacePermission(WorkspacePermissions.ManageMembers)]
    [ProducesResponseType(typeof(MemberDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<MemberDto> ChangeRole(Guid workspaceId, Guid userId, ChangeMemberRoleRequest request, CancellationToken cancellationToken) =>
        _workspaces.ChangeRoleAsync(workspaceId, userId, request, cancellationToken);

    /// <summary>
    /// Removes a member, or leaves the workspace when <paramref name="userId"/> is the caller.
    /// </summary>
    [HttpDelete("{workspaceId:guid}/members/{userId:guid}")]
    [WorkspacePermission(WorkspacePermissions.Read)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveMember(Guid workspaceId, Guid userId, CancellationToken cancellationToken)
    {
        await _workspaces.RemoveMemberAsync(workspaceId, userId, cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Invitations sent from this workspace.
    /// </summary>
    [HttpGet("{workspaceId:guid}/invitations")]
    [WorkspacePermission(WorkspacePermissions.ManageMembers)]
    [ProducesResponseType(typeof(IReadOnlyList<InvitationDto>), StatusCodes.Status200OK)]
    public Task<IReadOnlyList<InvitationDto>> Invitations(Guid workspaceId, CancellationToken cancellationToken) =>
        _workspaces.ListInvitationsAsync(workspaceId, cancellationToken);

    /// <summary>
    /// Invites someone by email. The response carries the one-time token, which is also emailed.
    /// </summary>
    [HttpPost("{workspaceId:guid}/invitations")]
    [WorkspacePermission(WorkspacePermissions.ManageMembers)]
    [ProducesResponseType(typeof(InvitationDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<InvitationDto>> Invite(Guid workspaceId, CreateInvitationRequest request, CancellationToken cancellationToken)
    {
        var invitation = await _workspaces.InviteAsync(workspaceId, request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, invitation);
    }

    /// <summary>
    /// Revokes a pending invitation.
    /// </summary>
    [HttpDelete("{workspaceId:guid}/invitations/{invitationId:guid}")]
    [WorkspacePermission(WorkspacePermissions.ManageMembers)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RevokeInvitation(Guid workspaceId, Guid invitationId, CancellationToken cancellationToken)
    {
        await _workspaces.RevokeInvitationAsync(workspaceId, invitationId, cancellationToken);
        return NoContent();
    }
}

/// <summary>
/// Accepting an invitation happens outside any workspace the caller already belongs to.
/// </summary>
[Route("api/invitations")]
[Authorize]
public sealed class InvitationsController : ApiControllerBase
{
    private readonly IWorkspaceService _workspaces;

    public InvitationsController(IWorkspaceService workspaces)
    {
        _workspaces = workspaces;
    }

    /// <summary>
    /// Joins the workspace of an invitation sent to the caller's email address.
    /// </summary>
    [HttpPost("accept")]
    [ProducesResponseType(typeof(WorkspaceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public Task<WorkspaceDto> Accept(AcceptInvitationRequest request, CancellationToken cancellationToken) =>
        _workspaces.AcceptInvitationAsync(request, cancellationToken);
}
