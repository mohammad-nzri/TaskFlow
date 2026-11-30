using TaskFlow.Application.Features.Auth;
using TaskFlow.Application.Features.Labels;
using TaskFlow.Domain.Enums;

namespace TaskFlow.Application.Features.Tasks;

/// <summary>
/// A card as shown on the board. <see cref="Version"/> must be sent back when the card is moved or edited.
/// </summary>
public sealed record TaskCardDto(
    Guid Id,
    string Key,
    string Title,
    TaskPriority Priority,
    DateTimeOffset? DueDate,
    UserSummaryDto? Assignee,
    IReadOnlyList<LabelDto> Labels,
    int ChecklistDone,
    int ChecklistTotal,
    int CommentCount,
    double Position,
    uint Version);

public sealed record BoardColumnDto(Guid Id, string Name, ColumnCategory Category, int Position, IReadOnlyList<TaskCardDto> Tasks);

public sealed record BoardDto(Guid ProjectId, string ProjectName, string ProjectKey, string Color, bool IsArchived, IReadOnlyList<BoardColumnDto> Columns)
{
    /// <summary>
    /// The caller's role, filled in per request (the rest of the board is cached and shared).
    /// </summary>
    public ProjectRole? MyRole { get; init; }
}

public sealed record ChecklistItemDto(Guid Id, string Text, bool IsDone, int Position);

public sealed record TaskDetailsDto(
    Guid Id,
    Guid WorkspaceId,
    Guid ProjectId,
    string Key,
    int Number,
    string Title,
    string? Description,
    TaskPriority Priority,
    DateTimeOffset? DueDate,
    Guid ColumnId,
    string ColumnName,
    ColumnCategory ColumnCategory,
    UserSummaryDto? Assignee,
    UserSummaryDto? Reporter,
    IReadOnlyList<LabelDto> Labels,
    IReadOnlyList<ChecklistItemDto> Checklist,
    int CommentCount,
    DateTimeOffset? CompletedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    uint Version);

public sealed record TaskSummaryDto(
    Guid Id,
    Guid ProjectId,
    string Key,
    string Title,
    TaskPriority Priority,
    DateTimeOffset? DueDate,
    Guid ColumnId,
    string ColumnName,
    ColumnCategory ColumnCategory,
    UserSummaryDto? Assignee,
    IReadOnlyList<LabelDto> Labels,
    int CommentCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    uint Version);

public sealed record CreateTaskResult(TaskDetailsDto Task, bool Replayed);

public enum TaskSortField
{
    Created,
    Updated,
    DueDate,
    Priority,
    Title,
    Number
}
