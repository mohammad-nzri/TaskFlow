namespace TaskFlow.Domain.Common;

/// <summary>
/// Entities whose creation and last change times are stamped on save.
/// </summary>
public interface IHasTimestamps
{
    DateTimeOffset CreatedAt { get; set; }

    DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Entities that belong to exactly one workspace (tenant).
/// </summary>
public interface IWorkspaceScoped
{
    Guid WorkspaceId { get; }
}

/// <summary>
/// Entities whose inserts, updates and deletes are written to the audit log.
/// </summary>
public interface IAuditable;
