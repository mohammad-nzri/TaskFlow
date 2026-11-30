using Microsoft.AspNetCore.Mvc;
using TaskFlow.API.Security;
using TaskFlow.Application.Features.Teams;
using TaskFlow.Domain.Security;

namespace TaskFlow.API.Controllers;

/// <summary>
/// Teams group workspace members so projects can be shared with many people at once.
/// </summary>
[Route("api/workspaces/{workspaceId:guid}/teams")]
[WorkspacePermission(WorkspacePermissions.Read)]
public sealed class TeamsController : ApiControllerBase
{
    private readonly ITeamService _teams;

    public TeamsController(ITeamService teams)
    {
        _teams = teams;
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<TeamDto>), StatusCodes.Status200OK)]
    public Task<IReadOnlyList<TeamDto>> List(Guid workspaceId, CancellationToken cancellationToken) => _teams.ListAsync(workspaceId, cancellationToken);

    [HttpGet("{teamId:guid}")]
    [ProducesResponseType(typeof(TeamDto), StatusCodes.Status200OK)]
    public Task<TeamDto> Get(Guid workspaceId, Guid teamId, CancellationToken cancellationToken) => _teams.GetAsync(workspaceId, teamId, cancellationToken);

    [HttpPost]
    [WorkspacePermission(WorkspacePermissions.ManageTeams)]
    [ProducesResponseType(typeof(TeamDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<TeamDto>> Create(Guid workspaceId, SaveTeamRequest request, CancellationToken cancellationToken)
    {
        var team = await _teams.CreateAsync(workspaceId, request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { workspaceId, teamId = team.Id }, team);
    }

    [HttpPut("{teamId:guid}")]
    [WorkspacePermission(WorkspacePermissions.ManageTeams)]
    [ProducesResponseType(typeof(TeamDto), StatusCodes.Status200OK)]
    public Task<TeamDto> Update(Guid workspaceId, Guid teamId, SaveTeamRequest request, CancellationToken cancellationToken) =>
        _teams.UpdateAsync(workspaceId, teamId, request, cancellationToken);

    [HttpDelete("{teamId:guid}")]
    [WorkspacePermission(WorkspacePermissions.ManageTeams)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid workspaceId, Guid teamId, CancellationToken cancellationToken)
    {
        await _teams.DeleteAsync(workspaceId, teamId, cancellationToken);
        return NoContent();
    }

    [HttpPut("{teamId:guid}/members/{userId:guid}")]
    [WorkspacePermission(WorkspacePermissions.ManageTeams)]
    [ProducesResponseType(typeof(TeamDto), StatusCodes.Status200OK)]
    public Task<TeamDto> AddMember(Guid workspaceId, Guid teamId, Guid userId, CancellationToken cancellationToken) =>
        _teams.AddMemberAsync(workspaceId, teamId, userId, cancellationToken);

    [HttpDelete("{teamId:guid}/members/{userId:guid}")]
    [WorkspacePermission(WorkspacePermissions.ManageTeams)]
    [ProducesResponseType(typeof(TeamDto), StatusCodes.Status200OK)]
    public Task<TeamDto> RemoveMember(Guid workspaceId, Guid teamId, Guid userId, CancellationToken cancellationToken) =>
        _teams.RemoveMemberAsync(workspaceId, teamId, userId, cancellationToken);
}
