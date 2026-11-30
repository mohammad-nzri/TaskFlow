using TaskFlow.Domain.Common;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Events;

namespace TaskFlow.Domain.Entities;

public sealed class Project : BaseEntity, IWorkspaceScoped, IHasTimestamps, IAuditable
{
    private Project()
    {
    }

    public Project(Guid workspaceId, string name, string key, string? description, string color, ProjectVisibility visibility, Guid createdById)
    {
        WorkspaceId = workspaceId;
        Name = name.Trim();
        Key = key.Trim().ToUpperInvariant();
        Description = Normalize(description);
        Color = color;
        Visibility = visibility;
        CreatedById = createdById;
    }

    public Guid WorkspaceId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>
    /// Short uppercase prefix for task numbers, e.g. <c>WEB</c> in <c>WEB-42</c>.
    /// </summary>
    public string Key { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public string Color { get; private set; } = "#6366F1";

    public ProjectVisibility Visibility { get; private set; }

    public bool IsArchived { get; private set; }

    public Guid CreatedById { get; private set; }

    /// <summary>
    /// Last task number handed out. Incremented with a single <c>UPDATE ... RETURNING</c>, so parallel
    /// task creation never produces duplicate numbers.
    /// </summary>
    public int LastTaskNumber { get; private set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public void Update(string name, string? description, string color, ProjectVisibility visibility)
    {
        var accessChanged = visibility != Visibility;
        Name = name.Trim();
        Description = Normalize(description);
        Color = color;
        Visibility = visibility;

        Raise(new ProjectChangedEvent(WorkspaceId, Id));
        if (accessChanged)
            Raise(new ProjectAccessChangedEvent(WorkspaceId, Id));
    }

    public void Archive()
    {
        IsArchived = true;
        Raise(new ProjectChangedEvent(WorkspaceId, Id));
    }

    public void Restore()
    {
        IsArchived = false;
        Raise(new ProjectChangedEvent(WorkspaceId, Id));
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed class ProjectMember : BaseEntity, IWorkspaceScoped, IAuditable
{
    private ProjectMember()
    {
    }

    public ProjectMember(Guid workspaceId, Guid projectId, Guid userId, ProjectRole role)
    {
        WorkspaceId = workspaceId;
        ProjectId = projectId;
        UserId = userId;
        Role = role;
    }

    public Guid WorkspaceId { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid UserId { get; private set; }

    public ProjectRole Role { get; private set; }

    public void ChangeRole(ProjectRole role) => Role = role;
}

public sealed class ProjectTeam : BaseEntity, IWorkspaceScoped, IAuditable
{
    private ProjectTeam()
    {
    }

    public ProjectTeam(Guid workspaceId, Guid projectId, Guid teamId, ProjectRole role)
    {
        WorkspaceId = workspaceId;
        ProjectId = projectId;
        TeamId = teamId;
        Role = role;
    }

    public Guid WorkspaceId { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid TeamId { get; private set; }

    public ProjectRole Role { get; private set; }

    public void ChangeRole(ProjectRole role) => Role = role;
}

public sealed class BoardColumn : BaseEntity, IWorkspaceScoped, IAuditable
{
    private BoardColumn()
    {
    }

    public BoardColumn(Guid workspaceId, Guid projectId, string name, ColumnCategory category, int position)
    {
        WorkspaceId = workspaceId;
        ProjectId = projectId;
        Name = name.Trim();
        Category = category;
        Position = position;
    }

    public Guid WorkspaceId { get; private set; }

    public Guid ProjectId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public ColumnCategory Category { get; private set; }

    public int Position { get; private set; }

    public void Update(string name, ColumnCategory category)
    {
        Name = name.Trim();
        Category = category;
    }

    public void MoveTo(int position) => Position = position;

    /// <summary>
    /// The four columns every new project starts with.
    /// </summary>
    public static IEnumerable<BoardColumn> Defaults(Guid workspaceId, Guid projectId) =>
    [
        new(workspaceId, projectId, "Todo", ColumnCategory.Todo, 0),
        new(workspaceId, projectId, "In progress", ColumnCategory.InProgress, 1),
        new(workspaceId, projectId, "Review", ColumnCategory.Review, 2),
        new(workspaceId, projectId, "Done", ColumnCategory.Done, 3)
    ];
}

public sealed class Label : BaseEntity, IWorkspaceScoped, IAuditable
{
    private Label()
    {
    }

    public Label(Guid workspaceId, string name, string color)
    {
        WorkspaceId = workspaceId;
        Name = name.Trim();
        Color = color;
    }

    public Guid WorkspaceId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Color { get; private set; } = string.Empty;

    public void Update(string name, string color)
    {
        Name = name.Trim();
        Color = color;
    }
}
