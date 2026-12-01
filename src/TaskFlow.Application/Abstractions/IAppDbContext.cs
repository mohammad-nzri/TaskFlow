using Microsoft.EntityFrameworkCore;
using TaskFlow.Domain.Entities;

namespace TaskFlow.Application.Abstractions;

/// <summary>
/// The application's view of the database. Handlers query the sets with LINQ; the few operations that
/// need database-specific SQL to be atomic are exposed as methods.
/// </summary>
public interface IAppDbContext
{
    DbSet<User> Users { get; }

    DbSet<RefreshToken> RefreshTokens { get; }

    DbSet<Workspace> Workspaces { get; }

    DbSet<WorkspaceMember> WorkspaceMembers { get; }

    DbSet<WorkspaceInvitation> WorkspaceInvitations { get; }

    DbSet<Team> Teams { get; }

    DbSet<TeamMember> TeamMembers { get; }

    DbSet<Project> Projects { get; }

    DbSet<ProjectMember> ProjectMembers { get; }

    DbSet<ProjectTeam> ProjectTeams { get; }

    DbSet<BoardColumn> BoardColumns { get; }

    DbSet<TaskItem> Tasks { get; }

    DbSet<TaskLabel> TaskLabels { get; }

    DbSet<ChecklistItem> ChecklistItems { get; }

    DbSet<Label> Labels { get; }

    DbSet<Comment> Comments { get; }

    DbSet<ActivityEntry> Activities { get; }

    DbSet<Notification> Notifications { get; }

    DbSet<AuditLog> AuditLogs { get; }

    DbSet<IdempotencyRecord> IdempotencyRecords { get; }

    /// <summary>
    /// Saves tracked changes. A stale row version surfaces as a
    /// <see cref="Domain.Exceptions.ConcurrencyConflictException"/>.
    /// </summary>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <paramref name="work"/> in a database transaction. Domain events raised inside are published
    /// only after the commit.
    /// </summary>
    Task<T> InTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inside a transaction, takes the project's row lock so card positions on its board are computed by
    /// one request at a time. Task creation takes the same lock when it reserves a task number.
    /// </summary>
    Task LockBoardAsync(Guid projectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inside a transaction, takes the workspace's row lock so membership changes that depend on the
    /// number of owners (role changes, removals, leaving) run one at a time.
    /// </summary>
    Task LockWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inside a transaction, takes a named lock that is held until the transaction ends, so work that
    /// must not run twice at the same time (such as a job on two servers) runs one at a time.
    /// </summary>
    Task LockNamedAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically reserves the next task number of a project.
    /// </summary>
    Task<int> NextTaskNumberAsync(Guid projectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts the record unless one with the same user, scope and key exists. Returns <c>false</c> when
    /// another request got there first. Inside a transaction, a parallel insert of the same key waits for
    /// the other transaction to finish.
    /// </summary>
    Task<bool> TryInsertIdempotencyRecordAsync(IdempotencyRecord record, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks an entity that was inserted outside the change tracker as existing, so later edits update it.
    /// </summary>
    void AttachExisting<TEntity>(TEntity entity) where TEntity : class;

    /// <summary>
    /// Makes the next save of <paramref name="task"/> succeed only if the stored row still has
    /// <paramref name="version"/>; otherwise the save fails with a concurrency conflict.
    /// </summary>
    void ExpectVersion(TaskItem task, uint version);
}
