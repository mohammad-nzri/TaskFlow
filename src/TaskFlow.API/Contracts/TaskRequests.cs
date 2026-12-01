using System.ComponentModel.DataAnnotations;
using TaskFlow.Application.Features.Tasks;
using TaskFlow.Domain.Enums;

namespace TaskFlow.API.Contracts;

public sealed record CreateTaskRequest(
    string Title,
    string? Description,
    TaskPriority Priority = TaskPriority.Medium,
    DateTimeOffset? DueDate = null,
    Guid? ColumnId = null,
    Guid? AssigneeId = null,
    IReadOnlyList<Guid>? LabelIds = null);

/// <summary>
/// Full task update. <c>Version</c> is the value read with the task; omit it to overwrite unconditionally.
/// </summary>
public sealed record UpdateTaskRequest(
    string Title,
    string? Description,
    TaskPriority Priority,
    DateTimeOffset? DueDate,
    IReadOnlyList<Guid>? LabelIds,
    uint? Version);

public sealed record AssignTaskRequest(Guid? AssigneeId, uint? Version);

/// <summary>
/// <c>Index</c> is the 0-based position in the target column, counted without the moved card.
/// <c>Version</c> is required: moves always check for concurrent changes.
/// </summary>
public sealed record MoveTaskRequest(Guid ColumnId, int Index, [Required] uint? Version);

public sealed record ChecklistItemRequest(string Text, bool IsDone = false);

public sealed class TaskSearchRequest
{
    public Guid? ProjectId { get; init; }
    public Guid? AssigneeId { get; init; }
    public bool? Unassigned { get; init; }
    public bool AssignedToMe { get; init; }
    public ColumnCategory? Status { get; init; }
    public TaskPriority? Priority { get; init; }
    public Guid? LabelId { get; init; }
    public DateTimeOffset? DueFrom { get; init; }
    public DateTimeOffset? DueTo { get; init; }
    public bool Overdue { get; init; }
    public bool IncludeCompleted { get; init; } = true;
    public string? Search { get; init; }
    public TaskSortField SortBy { get; init; } = TaskSortField.Created;
    public bool Descending { get; init; } = true;
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}
