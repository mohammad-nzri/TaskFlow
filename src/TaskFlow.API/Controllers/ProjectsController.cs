using Microsoft.AspNetCore.Mvc;
using TaskFlow.API.Contracts;
using TaskFlow.API.Security;
using TaskFlow.Application.Features.Activity;
using TaskFlow.Application.Features.Projects;
using TaskFlow.Application.Features.Tasks;
using TaskFlow.Application.Features.Tasks.Commands;
using TaskFlow.Application.Features.Tasks.Queries;
using TaskFlow.Domain.Security;
using TaskFlow.SharedKernel.Mediator;
using TaskFlow.SharedKernel.Paging;

namespace TaskFlow.API.Controllers;

/// <summary>
/// Projects, their access lists, board columns and boards.
/// </summary>
/// <remarks>
/// Workspace membership is checked by the route policy; project-level rights (private projects,
/// project roles, team grants) are checked by the application layer.
/// </remarks>
[Route("api/workspaces/{workspaceId:guid}/projects")]
[WorkspacePermission(WorkspacePermissions.Read)]
public sealed class ProjectsController : ApiControllerBase
{
    private readonly IProjectService _projects;
    private readonly IMediator _mediator;

    public ProjectsController(IProjectService projects, IMediator mediator)
    {
        _projects = projects;
        _mediator = mediator;
    }

    /// <summary>
    /// Projects the caller can see, page by page.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<ProjectDto>), StatusCodes.Status200OK)]
    public Task<PagedResult<ProjectDto>> List(Guid workspaceId, [FromQuery] ProjectListQuery query, CancellationToken cancellationToken) =>
        _projects.ListAsync(workspaceId, query, cancellationToken);

    [HttpGet("{projectId:guid}")]
    [ProducesResponseType(typeof(ProjectDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ProjectDto> Get(Guid workspaceId, Guid projectId, CancellationToken cancellationToken) =>
        _projects.GetAsync(workspaceId, projectId, cancellationToken);

    /// <summary>
    /// Creates a project with the default Todo / In progress / Review / Done columns.
    /// </summary>
    [HttpPost]
    [WorkspacePermission(WorkspacePermissions.CreateProjects)]
    [ProducesResponseType(typeof(ProjectDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ProjectDto>> Create(Guid workspaceId, CreateProjectRequest request, CancellationToken cancellationToken)
    {
        var project = await _projects.CreateAsync(workspaceId, request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { workspaceId, projectId = project.Id }, project);
    }

    [HttpPut("{projectId:guid}")]
    [ProducesResponseType(typeof(ProjectDto), StatusCodes.Status200OK)]
    public Task<ProjectDto> Update(Guid workspaceId, Guid projectId, UpdateProjectRequest request, CancellationToken cancellationToken) =>
        _projects.UpdateAsync(workspaceId, projectId, request, cancellationToken);

    [HttpPost("{projectId:guid}/archive")]
    [ProducesResponseType(typeof(ProjectDto), StatusCodes.Status200OK)]
    public Task<ProjectDto> Archive(Guid workspaceId, Guid projectId, CancellationToken cancellationToken) =>
        _projects.SetArchivedAsync(workspaceId, projectId, true, cancellationToken);

    [HttpPost("{projectId:guid}/restore")]
    [ProducesResponseType(typeof(ProjectDto), StatusCodes.Status200OK)]
    public Task<ProjectDto> Restore(Guid workspaceId, Guid projectId, CancellationToken cancellationToken) =>
        _projects.SetArchivedAsync(workspaceId, projectId, false, cancellationToken);

    [HttpDelete("{projectId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid workspaceId, Guid projectId, CancellationToken cancellationToken)
    {
        await _projects.DeleteAsync(workspaceId, projectId, cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Members and teams granted access to the project.
    /// </summary>
    [HttpGet("{projectId:guid}/access")]
    [ProducesResponseType(typeof(ProjectAccessDto), StatusCodes.Status200OK)]
    public Task<ProjectAccessDto> Access(Guid workspaceId, Guid projectId, CancellationToken cancellationToken) =>
        _projects.GetAccessAsync(workspaceId, projectId, cancellationToken);

    [HttpPut("{projectId:guid}/members/{userId:guid}")]
    [ProducesResponseType(typeof(ProjectAccessDto), StatusCodes.Status200OK)]
    public Task<ProjectAccessDto> SetMember(Guid workspaceId, Guid projectId, Guid userId, SetProjectMemberRequest request, CancellationToken cancellationToken) =>
        _projects.SetMemberAsync(workspaceId, projectId, userId, request, cancellationToken);

    [HttpDelete("{projectId:guid}/members/{userId:guid}")]
    [ProducesResponseType(typeof(ProjectAccessDto), StatusCodes.Status200OK)]
    public Task<ProjectAccessDto> RemoveMember(Guid workspaceId, Guid projectId, Guid userId, CancellationToken cancellationToken) =>
        _projects.RemoveMemberAsync(workspaceId, projectId, userId, cancellationToken);

    [HttpPut("{projectId:guid}/teams/{teamId:guid}")]
    [ProducesResponseType(typeof(ProjectAccessDto), StatusCodes.Status200OK)]
    public Task<ProjectAccessDto> SetTeam(Guid workspaceId, Guid projectId, Guid teamId, SetProjectMemberRequest request, CancellationToken cancellationToken) =>
        _projects.SetTeamAsync(workspaceId, projectId, teamId, request, cancellationToken);

    [HttpDelete("{projectId:guid}/teams/{teamId:guid}")]
    [ProducesResponseType(typeof(ProjectAccessDto), StatusCodes.Status200OK)]
    public Task<ProjectAccessDto> RemoveTeam(Guid workspaceId, Guid projectId, Guid teamId, CancellationToken cancellationToken) =>
        _projects.RemoveTeamAsync(workspaceId, projectId, teamId, cancellationToken);

    [HttpPost("{projectId:guid}/columns")]
    [ProducesResponseType(typeof(IReadOnlyList<ColumnDto>), StatusCodes.Status200OK)]
    public Task<IReadOnlyList<ColumnDto>> AddColumn(Guid workspaceId, Guid projectId, SaveColumnRequest request, CancellationToken cancellationToken) =>
        _projects.AddColumnAsync(workspaceId, projectId, request, cancellationToken);

    [HttpPut("{projectId:guid}/columns/{columnId:guid}")]
    [ProducesResponseType(typeof(IReadOnlyList<ColumnDto>), StatusCodes.Status200OK)]
    public Task<IReadOnlyList<ColumnDto>> UpdateColumn(Guid workspaceId, Guid projectId, Guid columnId, SaveColumnRequest request, CancellationToken cancellationToken) =>
        _projects.UpdateColumnAsync(workspaceId, projectId, columnId, request, cancellationToken);

    [HttpPost("{projectId:guid}/columns/{columnId:guid}/move")]
    [ProducesResponseType(typeof(IReadOnlyList<ColumnDto>), StatusCodes.Status200OK)]
    public Task<IReadOnlyList<ColumnDto>> MoveColumn(Guid workspaceId, Guid projectId, Guid columnId, MoveColumnRequest request, CancellationToken cancellationToken) =>
        _projects.MoveColumnAsync(workspaceId, projectId, columnId, request, cancellationToken);

    /// <summary>
    /// Deletes an empty column. Columns that still hold tasks return 409 <c>column_not_empty</c>.
    /// </summary>
    [HttpDelete("{projectId:guid}/columns/{columnId:guid}")]
    [ProducesResponseType(typeof(IReadOnlyList<ColumnDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IReadOnlyList<ColumnDto>> DeleteColumn(Guid workspaceId, Guid projectId, Guid columnId, CancellationToken cancellationToken) =>
        _projects.DeleteColumnAsync(workspaceId, projectId, columnId, cancellationToken);

    /// <summary>
    /// The kanban board: columns in order, each with its cards in order.
    /// </summary>
    [HttpGet("{projectId:guid}/board")]
    [ProducesResponseType(typeof(BoardDto), StatusCodes.Status200OK)]
    public Task<BoardDto> Board(Guid workspaceId, Guid projectId, CancellationToken cancellationToken) =>
        _mediator.Send(new GetBoardQuery(workspaceId, projectId), cancellationToken);

    /// <summary>
    /// Creates a task in the project.
    /// </summary>
    /// <remarks>
    /// Send an <c>Idempotency-Key</c> header to make retries safe: repeating the request with the same key
    /// and body returns the task created the first time (200 with <c>Idempotent-Replayed: true</c>).
    /// Reusing a key with a different body returns 422 <c>idempotency_key_reused</c>.
    /// </remarks>
    [HttpPost("{projectId:guid}/tasks")]
    [ProducesResponseType(typeof(TaskDetailsDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(TaskDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TaskDetailsDto>> CreateTask(
        Guid workspaceId,
        Guid projectId,
        CreateTaskRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new CreateTaskCommand(
            workspaceId, projectId, request.Title, request.Description, request.Priority, request.DueDate,
            request.ColumnId, request.AssigneeId, request.LabelIds, idempotencyKey), cancellationToken);

        if (result.Replayed)
        {
            Response.Headers["Idempotent-Replayed"] = "true";
            return Ok(result.Task);
        }

        return CreatedAtAction(nameof(TasksController.Get), "Tasks", new { workspaceId, taskId = result.Task.Id }, result.Task);
    }

    /// <summary>
    /// Project activity, newest first, with cursor paging.
    /// </summary>
    [HttpGet("{projectId:guid}/activity")]
    [ProducesResponseType(typeof(CursorPage<ActivityDto>), StatusCodes.Status200OK)]
    public Task<CursorPage<ActivityDto>> Activity(Guid workspaceId, Guid projectId, [FromQuery] string? cursor,
        [FromQuery] int limit, [FromServices] IActivityService activity, CancellationToken cancellationToken) =>
        activity.ForProjectAsync(workspaceId, projectId, cursor, limit, cancellationToken);
}
