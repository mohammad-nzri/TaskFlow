namespace TaskFlow.Domain.Enums;

/// <summary>
/// Workspace roles, ordered from least to most privileged so they can be compared.
/// </summary>
public enum WorkspaceRole
{
    Viewer = 0,
    Member = 1,
    Admin = 2,
    Owner = 3
}

/// <summary>
/// Project roles, ordered from least to most privileged.
/// </summary>
public enum ProjectRole
{
    Viewer = 0,
    Editor = 1,
    Manager = 2
}

public enum ProjectVisibility
{
    /// <summary>Every workspace member can see the project.</summary>
    Workspace = 0,

    /// <summary>Only project members, their teams and workspace admins can see the project.</summary>
    Private = 1
}

public enum TaskPriority
{
    Low = 0,
    Medium = 1,
    High = 2,
    Urgent = 3
}

/// <summary>
/// What a board column means, independent of its display name. Reminders and digests skip tasks in
/// <see cref="Done"/> columns.
/// </summary>
public enum ColumnCategory
{
    Todo = 0,
    InProgress = 1,
    Review = 2,
    Done = 3
}

public enum ActivityType
{
    ProjectCreated,
    TaskCreated,
    TaskUpdated,
    TaskMoved,
    TaskAssigned,
    TaskUnassigned,
    TaskDeleted,
    CommentAdded,
    ChecklistItemAdded,
    ChecklistItemCompleted,
    ChecklistItemReopened
}

public enum NotificationType
{
    TaskAssigned,
    CommentAdded,
    TaskDueSoon,
    DailyDigest,
    InvitationReceived,
    RoleChanged
}

public enum AuditAction
{
    Created,
    Updated,
    Deleted
}
