using Microsoft.AspNetCore.Mvc;
using TaskFlow.API.Security;
using TaskFlow.Application.Features.Labels;
using TaskFlow.Domain.Security;

namespace TaskFlow.API.Controllers;

/// <summary>
/// Labels are shared by every project in a workspace.
/// </summary>
[Route("api/workspaces/{workspaceId:guid}/labels")]
[WorkspacePermission(WorkspacePermissions.Read)]
public sealed class LabelsController : ApiControllerBase
{
    private readonly ILabelService _labels;

    public LabelsController(ILabelService labels)
    {
        _labels = labels;
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<LabelDto>), StatusCodes.Status200OK)]
    public Task<IReadOnlyList<LabelDto>> List(Guid workspaceId, CancellationToken cancellationToken) => _labels.ListAsync(workspaceId, cancellationToken);

    [HttpPost]
    [WorkspacePermission(WorkspacePermissions.ManageLabels)]
    [ProducesResponseType(typeof(LabelDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<LabelDto>> Create(Guid workspaceId, SaveLabelRequest request, CancellationToken cancellationToken) =>
        StatusCode(StatusCodes.Status201Created, await _labels.CreateAsync(workspaceId, request, cancellationToken));

    [HttpPut("{labelId:guid}")]
    [WorkspacePermission(WorkspacePermissions.ManageLabels)]
    [ProducesResponseType(typeof(LabelDto), StatusCodes.Status200OK)]
    public Task<LabelDto> Update(Guid workspaceId, Guid labelId, SaveLabelRequest request, CancellationToken cancellationToken) =>
        _labels.UpdateAsync(workspaceId, labelId, request, cancellationToken);

    [HttpDelete("{labelId:guid}")]
    [WorkspacePermission(WorkspacePermissions.ManageLabels)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid workspaceId, Guid labelId, CancellationToken cancellationToken)
    {
        await _labels.DeleteAsync(workspaceId, labelId, cancellationToken);
        return NoContent();
    }
}
