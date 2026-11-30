using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Events;
using TaskFlow.Domain.Exceptions;
using TaskFlow.Domain.Security;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Application.Features.Tasks.Commands;

public sealed record AddChecklistItemCommand(Guid WorkspaceId, Guid TaskId, string Text) : IRequest<TaskDetailsDto>;

public sealed record UpdateChecklistItemCommand(Guid WorkspaceId, Guid TaskId, Guid ItemId, string Text, bool IsDone) : IRequest<TaskDetailsDto>;

public sealed record RemoveChecklistItemCommand(Guid WorkspaceId, Guid TaskId, Guid ItemId) : IRequest<TaskDetailsDto>;

internal sealed class ChecklistCommandHandler :
    IRequestHandler<AddChecklistItemCommand, TaskDetailsDto>,
    IRequestHandler<UpdateChecklistItemCommand, TaskDetailsDto>,
    IRequestHandler<RemoveChecklistItemCommand, TaskDetailsDto>
{
    private readonly IAppDbContext _db;
    private readonly IAccessControl _access;
    private readonly ICurrentUser _currentUser;
    private readonly IMediator _mediator;
    private readonly TaskReader _reader;
    private readonly TimeProvider _clock;

    public ChecklistCommandHandler(IAppDbContext db, IAccessControl access, ICurrentUser currentUser, IMediator mediator, TaskReader reader, TimeProvider clock)
    {
        _db = db;
        _access = access;
        _currentUser = currentUser;
        _mediator = mediator;
        _reader = reader;
        _clock = clock;
    }

    public async Task<TaskDetailsDto> Handle(AddChecklistItemCommand request, CancellationToken cancellationToken)
    {
        var task = await LoadAsync(request.WorkspaceId, request.TaskId, cancellationToken);
        var item = task.AddChecklistItem(request.Text);
        _db.ChecklistItems.Add(item);

        _db.Activities.Add(new ActivityEntry(task.WorkspaceId, task.ProjectId, task.Id, _currentUser.RequireUserId(), ActivityType.ChecklistItemAdded,
            _clock.GetUtcNow(), new Dictionary<string, string?> { ["text"] = item.Text }));

        return await SaveAsync(task, cancellationToken);
    }

    public async Task<TaskDetailsDto> Handle(UpdateChecklistItemCommand request, CancellationToken cancellationToken)
    {
        var task = await LoadAsync(request.WorkspaceId, request.TaskId, cancellationToken);
        var item = task.Checklist.FirstOrDefault(c => c.Id == request.ItemId) ?? throw new NotFoundException("Checklist item", request.ItemId);

        var wasDone = item.IsDone;
        item.Update(request.Text, request.IsDone);

        if (wasDone != request.IsDone)
        {
            _db.Activities.Add(new ActivityEntry(task.WorkspaceId, task.ProjectId, task.Id, _currentUser.RequireUserId(),
                request.IsDone ? ActivityType.ChecklistItemCompleted : ActivityType.ChecklistItemReopened,
                _clock.GetUtcNow(), new Dictionary<string, string?> { ["text"] = item.Text }));
        }

        return await SaveAsync(task, cancellationToken);
    }

    public async Task<TaskDetailsDto> Handle(RemoveChecklistItemCommand request, CancellationToken cancellationToken)
    {
        var task = await LoadAsync(request.WorkspaceId, request.TaskId, cancellationToken);
        var item = task.Checklist.FirstOrDefault(c => c.Id == request.ItemId) ?? throw new NotFoundException("Checklist item", request.ItemId);

        task.RemoveChecklistItem(item.Id);
        _db.ChecklistItems.Remove(item);
        return await SaveAsync(task, cancellationToken);
    }

    private async Task<TaskItem> LoadAsync(Guid workspaceId, Guid taskId, CancellationToken cancellationToken)
    {
        var task = await _reader.FindAsync(workspaceId, taskId, cancellationToken);
        await _access.DemandProjectAsync(workspaceId, task.ProjectId, ProjectPermissions.EditTasks, cancellationToken);
        return task;
    }

    private async Task<TaskDetailsDto> SaveAsync(TaskItem task, CancellationToken cancellationToken)
    {
        await _db.SaveChangesAsync(cancellationToken);
        // Cards show checklist progress, so the cached board is stale now.
        await _mediator.Publish(new BoardChangedEvent(task.WorkspaceId, task.ProjectId), cancellationToken);
        return await _reader.DetailsAsync(task, cancellationToken);
    }
}
