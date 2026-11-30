using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Boards;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Exceptions;
using TaskFlow.Domain.Security;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Application.Features.Tasks.Commands;

/// <summary>
/// Moves a card to <see cref="Index"/> (0-based) in <see cref="ColumnId"/>. The caller must send the
/// version it last saw; a stale version fails with <c>concurrency_conflict</c> so a drag made on an
/// outdated board never silently overwrites someone else's move.
/// </summary>
public sealed record MoveTaskCommand(Guid WorkspaceId, Guid TaskId, Guid ColumnId, int Index, uint ExpectedVersion) : IRequest<TaskDetailsDto>;

internal sealed class MoveTaskCommandHandler : IRequestHandler<MoveTaskCommand, TaskDetailsDto>
{
    private readonly IAppDbContext _db;
    private readonly IAccessControl _access;
    private readonly ICurrentUser _currentUser;
    private readonly TaskReader _reader;
    private readonly TimeProvider _clock;

    public MoveTaskCommandHandler(IAppDbContext db, IAccessControl access, ICurrentUser currentUser, TaskReader reader, TimeProvider clock)
    {
        _db = db;
        _access = access;
        _currentUser = currentUser;
        _reader = reader;
        _clock = clock;
    }

    public async Task<TaskDetailsDto> Handle(MoveTaskCommand request, CancellationToken cancellationToken)
    {
        var task = await _reader.FindAsync(request.WorkspaceId, request.TaskId, cancellationToken);
        await _access.DemandProjectAsync(request.WorkspaceId, task.ProjectId, ProjectPermissions.EditTasks, cancellationToken);

        if (task.Version != request.ExpectedVersion)
            throw new ConcurrencyConflictException("task");
        _db.ExpectVersion(task, request.ExpectedVersion);

        // Parallel moves on one board would otherwise compute their positions from the same neighbours.
        return await _db.InTransactionAsync(async ct =>
        {
            await _db.LockBoardAsync(task.ProjectId, ct);
            return await MoveAsync(task, request, ct);
        }, cancellationToken);
    }

    private async Task<TaskDetailsDto> MoveAsync(TaskItem task, MoveTaskCommand request, CancellationToken cancellationToken)
    {
        var target = await _db.BoardColumns.FirstOrDefaultAsync(c => c.Id == request.ColumnId && c.ProjectId == task.ProjectId, cancellationToken)
            ?? throw new DomainException("invalid_column", "The column does not belong to this task's project.");

        var siblings = await _db.Tasks
            .Where(t => t.ColumnId == target.Id && t.Id != task.Id)
            .OrderBy(t => t.Position).ThenBy(t => t.Id)
            .ToListAsync(cancellationToken);

        var index = Math.Clamp(request.Index, 0, siblings.Count);
        double? before = index > 0 ? siblings[index - 1].Position : null;
        double? after = index < siblings.Count ? siblings[index].Position : null;

        if (TaskPositioning.NeedsRebalance(before, after))
        {
            var positions = TaskPositioning.Sequence(siblings.Count + 1).ToList();
            for (int i = 0, slot = 0; i < siblings.Count; i++, slot++)
            {
                if (slot == index)
                    slot++;
                siblings[i].Reposition(positions[slot]);
            }

            before = index > 0 ? positions[index - 1] : null;
            after = index < siblings.Count ? positions[index + 1] : null;
        }

        var fromColumnId = task.ColumnId;
        var userId = _currentUser.RequireUserId();
        var now = _clock.GetUtcNow();

        task.MoveTo(target, TaskPositioning.Between(before, after), userId, now);

        if (fromColumnId != target.Id)
        {
            var fromName = await _db.BoardColumns.Where(c => c.Id == fromColumnId).Select(c => c.Name).FirstAsync(cancellationToken);
            _db.Activities.Add(new ActivityEntry(task.WorkspaceId, task.ProjectId, task.Id, userId, ActivityType.TaskMoved, now,
                new Dictionary<string, string?> { ["from"] = fromName, ["to"] = target.Name }));
        }

        await _db.SaveChangesAsync(cancellationToken);
        return await _reader.DetailsAsync(task, cancellationToken);
    }
}
