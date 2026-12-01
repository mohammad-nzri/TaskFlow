using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
/// Creates a task. With an <see cref="IdempotencyKey"/>, retries and parallel duplicates of the same
/// request create exactly one task and all receive it.
/// </summary>
public sealed record CreateTaskCommand(
    Guid WorkspaceId,
    Guid ProjectId,
    string Title,
    string? Description,
    TaskPriority Priority,
    DateTimeOffset? DueDate,
    Guid? ColumnId,
    Guid? AssigneeId,
    IReadOnlyList<Guid>? LabelIds,
    string? IdempotencyKey = null) : IRequest<CreateTaskResult>;

internal sealed class CreateTaskCommandHandler : IRequestHandler<CreateTaskCommand, CreateTaskResult>
{
    public const string IdempotencyScope = "task.create";

    private readonly IAppDbContext _db;
    private readonly IAccessControl _access;
    private readonly ICurrentUser _currentUser;
    private readonly TaskReader _reader;
    private readonly TimeProvider _clock;

    public CreateTaskCommandHandler(IAppDbContext db, IAccessControl access, ICurrentUser currentUser, TaskReader reader, TimeProvider clock)
    {
        _db = db;
        _access = access;
        _currentUser = currentUser;
        _reader = reader;
        _clock = clock;
    }

    public async Task<CreateTaskResult> Handle(CreateTaskCommand request, CancellationToken cancellationToken)
    {
        await _access.DemandProjectAsync(request.WorkspaceId, request.ProjectId, ProjectPermissions.EditTasks, cancellationToken);
        var userId = _currentUser.RequireUserId();

        if (request.IdempotencyKey is null)
        {
            return await _db.InTransactionAsync(async ct =>
            {
                var task = await CreateAsync(request, userId, ct);
                await _db.SaveChangesAsync(ct);
                return new CreateTaskResult(await _reader.DetailsAsync(task, ct), Replayed: false);
            }, cancellationToken);
        }

        var fingerprint = Fingerprint(request);
        try
        {
            return await _db.InTransactionAsync(async ct =>
            {
                var record = new IdempotencyRecord(userId, IdempotencyScope, request.IdempotencyKey, fingerprint, _clock.GetUtcNow());

                // A parallel request with the same key blocks here until the other transaction ends.
                if (!await _db.TryInsertIdempotencyRecordAsync(record, ct))
                    throw new KeyAlreadyUsed();

                _db.AttachExisting(record);
                var task = await CreateAsync(request, userId, ct);
                record.Complete(task.Id);
                await _db.SaveChangesAsync(ct);

                return new CreateTaskResult(await _reader.DetailsAsync(task, ct), Replayed: false);
            }, cancellationToken);
        }
        catch (KeyAlreadyUsed)
        {
            return await ReplayAsync(request, userId, fingerprint, cancellationToken);
        }
    }

    private async Task<TaskItem> CreateAsync(CreateTaskCommand request, Guid userId, CancellationToken cancellationToken)
    {
        // Same lock as card moves: the new card's position is computed from the current last card.
        await _db.LockBoardAsync(request.ProjectId, cancellationToken);

        var columns = await _db.BoardColumns.AsNoTracking()
            .Where(c => c.ProjectId == request.ProjectId)
            .OrderBy(c => c.Position).ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);

        var column = request.ColumnId is { } columnId
            ? columns.FirstOrDefault(c => c.Id == columnId) ?? throw new DomainException("invalid_column", "The column does not belong to this project.")
            : columns.First();

        if (request.AssigneeId is { } assigneeId
            && await _access.GetProjectAccessAsync(request.WorkspaceId, request.ProjectId, assigneeId, cancellationToken) is null)
            throw new DomainException("invalid_assignee", "The assignee must be able to see this project.");

        var labelIds = await ValidLabelsAsync(request.WorkspaceId, request.LabelIds, cancellationToken);
        var now = _clock.GetUtcNow();

        var last = await _db.Tasks.Where(t => t.ColumnId == column.Id).MaxAsync(t => (double?)t.Position, cancellationToken);
        var number = await _db.NextTaskNumberAsync(request.ProjectId, cancellationToken);

        var task = new TaskItem(request.WorkspaceId, request.ProjectId, column.Id, number, request.Title, request.Description,
            request.Priority, request.DueDate, userId, TaskPositioning.Between(last, null));

        task.SyncCompletion(column.Category, now);
        task.SetLabels(labelIds);
        if (request.AssigneeId is not null)
            task.AssignTo(request.AssigneeId, userId);
        task.RaiseCreated(userId);

        _db.Tasks.Add(task);
        _db.Activities.Add(new ActivityEntry(task.WorkspaceId, task.ProjectId, task.Id, userId, ActivityType.TaskCreated, now,
            new Dictionary<string, string?> { ["title"] = task.Title, ["column"] = column.Name }));

        return task;
    }

    private async Task<CreateTaskResult> ReplayAsync(CreateTaskCommand request, Guid userId, string fingerprint, CancellationToken cancellationToken)
    {
        var record = await _db.IdempotencyRecords.AsNoTracking()
            .FirstOrDefaultAsync(r => r.UserId == userId && r.Scope == IdempotencyScope && r.Key == request.IdempotencyKey, cancellationToken)
            ?? throw new ConflictException("idempotency_in_progress", "A request with this Idempotency-Key is still being processed. Retry shortly.");

        if (record.RequestHash != fingerprint)
            throw new DomainException("idempotency_key_reused", "This Idempotency-Key was already used with a different request body.");

        if (record.ResourceId is not { } taskId)
            throw new ConflictException("idempotency_in_progress", "A request with this Idempotency-Key is still being processed. Retry shortly.");

        return new CreateTaskResult(await _reader.DetailsAsync(request.WorkspaceId, taskId, cancellationToken), Replayed: true);
    }

    private async Task<IReadOnlyCollection<Guid>> ValidLabelsAsync(Guid workspaceId, IReadOnlyList<Guid>? labelIds, CancellationToken cancellationToken)
    {
        if (labelIds is null || labelIds.Count == 0)
            return [];

        var distinct = labelIds.Distinct().ToList();
        var found = await _db.Labels.Where(l => l.WorkspaceId == workspaceId && distinct.Contains(l.Id)).Select(l => l.Id).ToListAsync(cancellationToken);
        if (found.Count != distinct.Count)
            throw new DomainException("invalid_label", "One or more labels do not exist in this workspace.");

        return found;
    }

    internal static string Fingerprint(CreateTaskCommand request)
    {
        var canonical = JsonSerializer.Serialize(new
        {
            request.ProjectId,
            Title = request.Title.Trim(),
            Description = request.Description?.Trim(),
            request.Priority,
            DueDate = request.DueDate?.ToUniversalTime(),
            request.ColumnId,
            request.AssigneeId,
            Labels = request.LabelIds?.Distinct().Order().ToArray() ?? []
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary>
    /// Thrown inside the transaction to roll it back when another request owns the key.
    /// </summary>
    private sealed class KeyAlreadyUsed : Exception;
}
