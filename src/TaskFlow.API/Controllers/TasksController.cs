using Microsoft.AspNetCore.Mvc;
using TaskFlow.API.Contracts;
using TaskFlow.API.Security;
using TaskFlow.Application.Features.Activity;
using TaskFlow.Application.Features.Comments;
using TaskFlow.Application.Features.Tasks;
using TaskFlow.Application.Features.Tasks.Commands;
using TaskFlow.Application.Features.Tasks.Queries;
using TaskFlow.Domain.Security;
using TaskFlow.SharedKernel.Mediator;
using TaskFlow.SharedKernel.Paging;

namespace TaskFlow.API.Controllers;

/// <summary>
/// Tasks, their checklist, comments and history.
/// </summary>
/// <remarks>
/// Updates take the task's <c>version</c>: if someone changed the task since it was read, the request
/// returns 409 <c>concurrency_conflict</c> and the client should reload.
/// </remarks>
[Route("api/workspaces/{workspaceId:guid}/tasks")]
[WorkspacePermission(WorkspacePermissions.Read)]
public sealed class TasksController : ApiControllerBase
{
    private readonly IMediator _mediator;

    public TasksController(IMediator mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    /// Filters, searches, sorts and pages tasks across the projects the caller can see.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<TaskSummaryDto>), StatusCodes.Status200OK)]
    public Task<PagedResult<TaskSummaryDto>> Search(Guid workspaceId, [FromQuery] TaskSearchRequest request, CancellationToken cancellationToken) =>
        _mediator.Send(new SearchTasksQuery(
            workspaceId, request.ProjectId, request.AssigneeId, request.Unassigned, request.AssignedToMe, request.Status,
            request.Priority, request.LabelId, request.DueFrom, request.DueTo, request.Overdue, request.IncludeCompleted,
            request.Search, request.SortBy, request.Descending, request.Page, request.PageSize), cancellationToken);

    [HttpGet("{taskId:guid}")]
    [ProducesResponseType(typeof(TaskDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<TaskDetailsDto> Get(Guid workspaceId, Guid taskId, CancellationToken cancellationToken) =>
        _mediator.Send(new GetTaskQuery(workspaceId, taskId), cancellationToken);

    [HttpPut("{taskId:guid}")]
    [ProducesResponseType(typeof(TaskDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<TaskDetailsDto> Update(Guid workspaceId, Guid taskId, UpdateTaskRequest request, CancellationToken cancellationToken) =>
        _mediator.Send(new UpdateTaskCommand(workspaceId, taskId, request.Title, request.Description, request.Priority,
            request.DueDate, request.LabelIds, request.Version), cancellationToken);

    /// <summary>
    /// Assigns the task, or unassigns it with a null <c>assigneeId</c>.
    /// </summary>
    [HttpPut("{taskId:guid}/assignee")]
    [ProducesResponseType(typeof(TaskDetailsDto), StatusCodes.Status200OK)]
    public Task<TaskDetailsDto> Assign(Guid workspaceId, Guid taskId, AssignTaskRequest request, CancellationToken cancellationToken) =>
        _mediator.Send(new AssignTaskCommand(workspaceId, taskId, request.AssigneeId, request.Version), cancellationToken);

    /// <summary>
    /// Moves the card to a column and position (0-based index within the target column).
    /// </summary>
    [HttpPost("{taskId:guid}/move")]
    [ProducesResponseType(typeof(TaskDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<TaskDetailsDto> Move(Guid workspaceId, Guid taskId, MoveTaskRequest request, CancellationToken cancellationToken) =>
        _mediator.Send(new MoveTaskCommand(workspaceId, taskId, request.ColumnId, request.Index, request.Version!.Value), cancellationToken);

    [HttpDelete("{taskId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid workspaceId, Guid taskId, CancellationToken cancellationToken)
    {
        await _mediator.Send(new DeleteTaskCommand(workspaceId, taskId), cancellationToken);
        return NoContent();
    }

    [HttpPost("{taskId:guid}/checklist")]
    [ProducesResponseType(typeof(TaskDetailsDto), StatusCodes.Status200OK)]
    public Task<TaskDetailsDto> AddChecklistItem(Guid workspaceId, Guid taskId, ChecklistItemRequest request, CancellationToken cancellationToken) =>
        _mediator.Send(new AddChecklistItemCommand(workspaceId, taskId, request.Text), cancellationToken);

    [HttpPut("{taskId:guid}/checklist/{itemId:guid}")]
    [ProducesResponseType(typeof(TaskDetailsDto), StatusCodes.Status200OK)]
    public Task<TaskDetailsDto> UpdateChecklistItem(Guid workspaceId, Guid taskId, Guid itemId, ChecklistItemRequest request, CancellationToken cancellationToken) =>
        _mediator.Send(new UpdateChecklistItemCommand(workspaceId, taskId, itemId, request.Text, request.IsDone), cancellationToken);

    [HttpDelete("{taskId:guid}/checklist/{itemId:guid}")]
    [ProducesResponseType(typeof(TaskDetailsDto), StatusCodes.Status200OK)]
    public Task<TaskDetailsDto> RemoveChecklistItem(Guid workspaceId, Guid taskId, Guid itemId, CancellationToken cancellationToken) =>
        _mediator.Send(new RemoveChecklistItemCommand(workspaceId, taskId, itemId), cancellationToken);

    /// <summary>
    /// Comments, oldest first, with cursor paging.
    /// </summary>
    [HttpGet("{taskId:guid}/comments")]
    [ProducesResponseType(typeof(CursorPage<CommentDto>), StatusCodes.Status200OK)]
    public Task<CursorPage<CommentDto>> Comments(Guid workspaceId, Guid taskId, [FromQuery] string? cursor, [FromQuery] int limit,
        [FromServices] ICommentService comments, CancellationToken cancellationToken) =>
        comments.ListAsync(workspaceId, taskId, cursor, limit, cancellationToken);

    /// <summary>
    /// Adds a comment. <c>@name</c> mentions notify the mentioned members.
    /// </summary>
    [HttpPost("{taskId:guid}/comments")]
    [ProducesResponseType(typeof(CommentDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<CommentDto>> AddComment(Guid workspaceId, Guid taskId, SaveCommentRequest request,
        [FromServices] ICommentService comments, CancellationToken cancellationToken) =>
        StatusCode(StatusCodes.Status201Created, await comments.AddAsync(workspaceId, taskId, request, cancellationToken));

    [HttpPut("{taskId:guid}/comments/{commentId:guid}")]
    [ProducesResponseType(typeof(CommentDto), StatusCodes.Status200OK)]
    public Task<CommentDto> EditComment(Guid workspaceId, Guid taskId, Guid commentId, SaveCommentRequest request,
        [FromServices] ICommentService comments, CancellationToken cancellationToken) =>
        comments.EditAsync(workspaceId, taskId, commentId, request, cancellationToken);

    [HttpDelete("{taskId:guid}/comments/{commentId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteComment(Guid workspaceId, Guid taskId, Guid commentId,
        [FromServices] ICommentService comments, CancellationToken cancellationToken)
    {
        await comments.DeleteAsync(workspaceId, taskId, commentId, cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Task history (created, moved, assigned, commented...), newest first.
    /// </summary>
    [HttpGet("{taskId:guid}/activity")]
    [ProducesResponseType(typeof(CursorPage<ActivityDto>), StatusCodes.Status200OK)]
    public Task<CursorPage<ActivityDto>> Activity(Guid workspaceId, Guid taskId, [FromQuery] string? cursor, [FromQuery] int limit,
        [FromServices] IActivityService activity, CancellationToken cancellationToken) =>
        activity.ForTaskAsync(workspaceId, taskId, cursor, limit, cancellationToken);
}
