using TaskFlow.Domain.Boards;
using TaskFlow.Domain.Common;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Events;
using TaskFlow.Domain.Exceptions;

namespace TaskFlow.Domain.Entities;

/// <summary>
/// A card on a project board.
/// </summary>
/// <remarks>
/// <see cref="Version"/> maps to PostgreSQL's <c>xmin</c> system column. Every update is filtered on
/// the version that was read, so two people moving the same card at once cannot both win.
/// </remarks>
public sealed class TaskItem : BaseEntity, IWorkspaceScoped, IHasTimestamps, IAuditable
{
    public const int MaxChecklistItems = 50;

    private readonly List<TaskLabel> _labels = [];
    private readonly List<ChecklistItem> _checklist = [];

    private TaskItem()
    {
    }

    public TaskItem(
        Guid workspaceId,
        Guid projectId,
        Guid columnId,
        int number,
        string title,
        string? description,
        TaskPriority priority,
        DateTimeOffset? dueDate,
        Guid reporterId,
        double position)
    {
        WorkspaceId = workspaceId;
        ProjectId = projectId;
        ColumnId = columnId;
        Number = number;
        Title = title.Trim();
        Description = Normalize(description);
        Priority = priority;
        DueDate = dueDate;
        ReporterId = reporterId;
        Position = position;
    }

    public Guid WorkspaceId { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid ColumnId { get; private set; }

    public int Number { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public TaskPriority Priority { get; private set; }

    public DateTimeOffset? DueDate { get; private set; }

    public Guid? AssigneeId { get; private set; }

    public Guid ReporterId { get; private set; }

    public double Position { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>
    /// Set when the due-date reminder went out, so the hourly job notifies once per due date.
    /// </summary>
    public DateTimeOffset? ReminderSentAt { get; private set; }

    public int CommentCount { get; private set; }

    public uint Version { get; private set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public IReadOnlyCollection<TaskLabel> Labels => _labels;

    public IReadOnlyCollection<ChecklistItem> Checklist => _checklist;

    public void RaiseCreated(Guid actorId) =>
        Raise(new TaskCreatedEvent(WorkspaceId, ProjectId, Id, actorId, AssigneeId));

    /// <summary>
    /// Applies the edit and returns the names of the fields that actually changed.
    /// </summary>
    public IReadOnlyList<string> Update(string title, string? description, TaskPriority priority, DateTimeOffset? dueDate, Guid actorId)
    {
        var changed = new List<string>();
        description = Normalize(description);
        title = title.Trim();

        if (title != Title)
        {
            Title = title;
            changed.Add(nameof(Title));
        }

        if (description != Description)
        {
            Description = description;
            changed.Add(nameof(Description));
        }

        if (priority != Priority)
        {
            Priority = priority;
            changed.Add(nameof(Priority));
        }

        if (dueDate != DueDate)
        {
            DueDate = dueDate;
            ReminderSentAt = null;
            changed.Add(nameof(DueDate));
        }

        if (changed.Count > 0)
            Raise(new TaskUpdatedEvent(WorkspaceId, ProjectId, Id, actorId, changed));

        return changed;
    }

    public bool AssignTo(Guid? assigneeId, Guid actorId)
    {
        if (assigneeId == AssigneeId)
            return false;

        var previous = AssigneeId;
        AssigneeId = assigneeId;
        Raise(new TaskAssignedEvent(WorkspaceId, ProjectId, Id, actorId, previous, assigneeId));
        return true;
    }

    public void MoveTo(BoardColumn column, double position, Guid actorId, DateTimeOffset now)
    {
        if (column.ProjectId != ProjectId)
            throw new DomainException("invalid_column", "A task can only move between columns of its own project.");

        var from = ColumnId;
        ColumnId = column.Id;
        Position = position;

        CompletedAt = column.Category == ColumnCategory.Done ? CompletedAt ?? now : null;

        Raise(new TaskMovedEvent(WorkspaceId, ProjectId, Id, actorId, from, column.Id));
    }

    /// <summary>
    /// Keeps <see cref="CompletedAt"/> in line with the column the task was created in.
    /// </summary>
    public void SyncCompletion(ColumnCategory category, DateTimeOffset now) =>
        CompletedAt = category == ColumnCategory.Done ? CompletedAt ?? now : null;

    /// <summary>
    /// Used when a column is renumbered; not a user-visible move.
    /// </summary>
    public void Reposition(double position) => Position = position;

    public void MarkDeleted(Guid actorId) => Raise(new TaskDeletedEvent(WorkspaceId, ProjectId, Id, actorId));

    public void MarkReminderSent(DateTimeOffset now) => ReminderSentAt = now;

    public void IncrementCommentCount() => CommentCount++;

    public void DecrementCommentCount() => CommentCount = Math.Max(0, CommentCount - 1);

    public bool SetLabels(IReadOnlyCollection<Guid> labelIds)
    {
        var current = _labels.Select(l => l.LabelId).ToHashSet();
        if (current.SetEquals(labelIds))
            return false;

        _labels.RemoveAll(l => !labelIds.Contains(l.LabelId));
        foreach (var id in labelIds.Where(id => !current.Contains(id)))
            _labels.Add(new TaskLabel(Id, id));
        return true;
    }

    public ChecklistItem AddChecklistItem(string text)
    {
        if (_checklist.Count >= MaxChecklistItems)
            throw new DomainException("checklist_full", $"A task can have at most {MaxChecklistItems} checklist items.");

        var position = _checklist.Count == 0 ? 0 : _checklist.Max(c => c.Position) + 1;
        var item = new ChecklistItem(Id, text, position);
        _checklist.Add(item);
        return item;
    }

    public bool RemoveChecklistItem(Guid itemId)
    {
        var item = _checklist.FirstOrDefault(c => c.Id == itemId);
        return item is not null && _checklist.Remove(item);
    }

    public string DisplayKey(string projectKey) => $"{projectKey}-{Number}";

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed class TaskLabel
{
    private TaskLabel()
    {
    }

    public TaskLabel(Guid taskId, Guid labelId)
    {
        TaskId = taskId;
        LabelId = labelId;
    }

    public Guid TaskId { get; private set; }

    public Guid LabelId { get; private set; }
}

public sealed class ChecklistItem : BaseEntity
{
    private ChecklistItem()
    {
    }

    internal ChecklistItem(Guid taskId, string text, int position)
    {
        TaskId = taskId;
        Text = text.Trim();
        Position = position;
    }

    public Guid TaskId { get; private set; }

    public string Text { get; private set; } = string.Empty;

    public bool IsDone { get; private set; }

    public int Position { get; private set; }

    public void Update(string text, bool isDone)
    {
        Text = text.Trim();
        IsDone = isDone;
    }
}
