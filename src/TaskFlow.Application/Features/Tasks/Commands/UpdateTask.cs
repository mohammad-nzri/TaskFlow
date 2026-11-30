using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Exceptions;
using TaskFlow.Domain.Security;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Application.Features.Tasks.Commands;

/// <summary>
/// Edits a task. When <see cref="ExpectedVersion"/> is given the edit is rejected with
/// <c>concurrency_conflict</c> if someone changed the task in the meantime.
/// </summary>
public sealed record UpdateTaskCommand(
    Guid WorkspaceId,
    Guid TaskId,
    string Title,
    string? Description,
    TaskPriority Priority,
    DateTimeOffset? DueDate,
    IReadOnlyList<Guid>? LabelIds,
    uint? ExpectedVersion) : IRequest<TaskDetailsDto>;

public sealed record AssignTaskCommand(Guid WorkspaceId, Guid TaskId, Guid? AssigneeId, uint? ExpectedVersion) : IRequest<TaskDetailsDto>;

public sealed record DeleteTaskCommand(Guid WorkspaceId, Guid TaskId) : IRequest;

internal sealed class UpdateTaskCommandHandler :
    IRequestHandler<UpdateTaskCommand, TaskDetailsDto>,
    IRequestHandler<AssignTaskCommand, TaskDetailsDto>,
    IRequestHandler<DeleteTaskCommand, Unit>
{
    private readonly IAppDbContext _db;
    private readonly IAccessControl _access;
    private readonly ICurrentUser _currentUser;
    private readonly TaskReader _reader;
    private readonly TimeProvider _clock;

    public UpdateTaskCommandHandler(IAppDbContext db, IAccessControl access, ICurrentUser currentUser, TaskReader reader, TimeProvider clock)
    {
        _db = db;
        _access = access;
        _currentUser = currentUser;
        _reader = reader;
        _clock = clock;
    }

    public async Task<TaskDetailsDto> Handle(UpdateTaskCommand request, CancellationToken cancellationToken)
    {
        var task = await LoadForEditAsync(request.WorkspaceId, request.TaskId, request.ExpectedVersion, cancellationToken);
        var userId = _currentUser.RequireUserId();

        var changed = task.Update(request.Title, request.Description, request.Priority, request.DueDate, userId).ToList();

        if (request.LabelIds is not null)
        {
            var distinct = request.LabelIds.Distinct().ToList();
            var valid = await _db.Labels.Where(l => l.WorkspaceId == request.WorkspaceId && distinct.Contains(l.Id)).Select(l => l.Id).ToListAsync(cancellationToken);
            if (valid.Count != distinct.Count)
                throw new DomainException("invalid_label", "One or more labels do not exist in this workspace.");

            if (task.SetLabels(valid))
            {
                changed.Add("Labels");
                // Label rows live in their own table; touching the task row keeps its version meaningful.
                task.UpdatedAt = _clock.GetUtcNow();
            }
        }

        if (changed.Count > 0)
        {
            _db.Activities.Add(new ActivityEntry(task.WorkspaceId, task.ProjectId, task.Id, userId, ActivityType.TaskUpdated, _clock.GetUtcNow(),
                new Dictionary<string, string?> { ["fields"] = string.Join(",", changed) }));
            await _db.SaveChangesAsync(cancellationToken);
        }

        return await _reader.DetailsAsync(task, cancellationToken);
    }

    public async Task<TaskDetailsDto> Handle(AssignTaskCommand request, CancellationToken cancellationToken)
    {
        var task = await LoadForEditAsync(request.WorkspaceId, request.TaskId, request.ExpectedVersion, cancellationToken);
        var userId = _currentUser.RequireUserId();

        if (request.AssigneeId is { } assigneeId
            && await _access.GetProjectAccessAsync(task.WorkspaceId, task.ProjectId, assigneeId, cancellationToken) is null)
            throw new DomainException("invalid_assignee", "The assignee must be able to see this project.");

        if (task.AssignTo(request.AssigneeId, userId))
        {
            string? assigneeName = null;
            if (request.AssigneeId is { } id)
                assigneeName = await _db.Users.Where(u => u.Id == id).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken);

            _db.Activities.Add(new ActivityEntry(task.WorkspaceId, task.ProjectId, task.Id, userId,
                request.AssigneeId is null ? ActivityType.TaskUnassigned : ActivityType.TaskAssigned, _clock.GetUtcNow(),
                new Dictionary<string, string?> { ["assigneeId"] = request.AssigneeId?.ToString(), ["assignee"] = assigneeName }));

            await _db.SaveChangesAsync(cancellationToken);
        }

        return await _reader.DetailsAsync(task, cancellationToken);
    }

    public async Task<Unit> Handle(DeleteTaskCommand request, CancellationToken cancellationToken)
    {
        var task = await LoadForEditAsync(request.WorkspaceId, request.TaskId, null, cancellationToken);
        var userId = _currentUser.RequireUserId();
        var key = await _db.Projects.Where(p => p.Id == task.ProjectId).Select(p => p.Key).FirstAsync(cancellationToken);

        _db.Tasks.Remove(task);
        _db.Activities.Add(new ActivityEntry(task.WorkspaceId, task.ProjectId, task.Id, userId, ActivityType.TaskDeleted, _clock.GetUtcNow(),
            new Dictionary<string, string?> { ["key"] = task.DisplayKey(key), ["title"] = task.Title }));

        task.MarkDeleted(userId);
        await _db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }

    private async Task<TaskItem> LoadForEditAsync(Guid workspaceId, Guid taskId, uint? expectedVersion, CancellationToken cancellationToken)
    {
        var task = await _reader.FindAsync(workspaceId, taskId, cancellationToken);
        await _access.DemandProjectAsync(workspaceId, task.ProjectId, ProjectPermissions.EditTasks, cancellationToken);

        if (expectedVersion is { } version)
        {
            if (task.Version != version)
                throw new ConcurrencyConflictException("task");
            _db.ExpectVersion(task, version);
        }

        return task;
    }
}
