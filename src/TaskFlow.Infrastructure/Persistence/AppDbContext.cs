using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Domain.Common;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Exceptions;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Infrastructure.Persistence;

public sealed class AppDbContext : DbContext, IAppDbContext
{
    private readonly IMediator? _mediator;
    private readonly List<INotification> _pendingEvents = [];

    public AppDbContext(DbContextOptions<AppDbContext> options, IMediator? mediator = null)
        : base(options)
    {
        _mediator = mediator;
    }

    public DbSet<User> Users => Set<User>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<Workspace> Workspaces => Set<Workspace>();

    public DbSet<WorkspaceMember> WorkspaceMembers => Set<WorkspaceMember>();

    public DbSet<WorkspaceInvitation> WorkspaceInvitations => Set<WorkspaceInvitation>();

    public DbSet<Team> Teams => Set<Team>();

    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();

    public DbSet<Project> Projects => Set<Project>();

    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();

    public DbSet<ProjectTeam> ProjectTeams => Set<ProjectTeam>();

    public DbSet<BoardColumn> BoardColumns => Set<BoardColumn>();

    public DbSet<TaskItem> Tasks => Set<TaskItem>();

    public DbSet<TaskLabel> TaskLabels => Set<TaskLabel>();

    public DbSet<ChecklistItem> ChecklistItems => Set<ChecklistItem>();

    public DbSet<Label> Labels => Set<Label>();

    public DbSet<Comment> Comments => Set<Comment>();

    public DbSet<ActivityEntry> Activities => Set<ActivityEntry>();

    public DbSet<Notification> Notifications => Set<Notification>();

    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => typeof(BaseEntity).IsAssignableFrom(t.ClrType)))
        {
            modelBuilder.Entity(entityType.ClrType).Ignore(nameof(BaseEntity.DomainEvents));
            modelBuilder.Entity(entityType.ClrType).Property(nameof(BaseEntity.Id)).ValueGeneratedNever();
        }
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var events = CollectDomainEvents();
        int written;

        try
        {
            written = await base.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            var entity = ex.Entries.FirstOrDefault()?.Metadata.ClrType.Name ?? "record";
            throw new ConcurrencyConflictException(entity == nameof(TaskItem) ? "task" : entity.ToLowerInvariant());
        }

        if (Database.CurrentTransaction is null)
            await DispatchAsync(events, cancellationToken);
        else
            _pendingEvents.AddRange(events);

        return written;
    }

    public async Task<T> InTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default)
    {
        if (Database.CurrentTransaction is not null)
            return await work(cancellationToken);

        var strategy = Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            (Work: work, Context: this),
            async (_, state, ct) =>
            {
                _pendingEvents.Clear();
                await using var transaction = await state.Context.Database.BeginTransactionAsync(ct);
                try
                {
                    var result = await state.Work(ct);
                    await transaction.CommitAsync(ct);

                    var events = _pendingEvents.ToList();
                    _pendingEvents.Clear();
                    await DispatchAsync(events, ct);
                    return result;
                }
                catch
                {
                    _pendingEvents.Clear();
                    throw;
                }
            },
            verifySucceeded: null,
            cancellationToken);
    }

    public async Task LockBoardAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
            return;

        await Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM projects WHERE id = {projectId} FOR UPDATE")
            .ToListAsync(cancellationToken);
    }

    public async Task LockNamedAsync(string name, CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
            return;

        await Database
            .SqlQuery<int>($"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock(hashtext({name}))) AS l")
            .ToListAsync(cancellationToken);
    }

    public async Task LockWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
            return;

        await Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM workspaces WHERE id = {workspaceId} FOR UPDATE")
            .ToListAsync(cancellationToken);
    }

    public async Task<int> NextTaskNumberAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            var project = await Projects.FirstAsync(p => p.Id == projectId, cancellationToken);
            var entry = Entry(project).Property(p => p.LastTaskNumber);
            entry.CurrentValue++;
            return entry.CurrentValue;
        }

        // Row-level lock for the duration of the statement (or the surrounding transaction): two
        // parallel creates can never read the same number.
        var numbers = await Database
            .SqlQuery<int>($"UPDATE projects SET last_task_number = last_task_number + 1 WHERE id = {projectId} RETURNING last_task_number AS \"Value\"")
            .ToListAsync(cancellationToken);

        return numbers.Count == 1 ? numbers[0] : throw new NotFoundException("Project", projectId);
    }

    public async Task<bool> TryInsertIdempotencyRecordAsync(IdempotencyRecord record, CancellationToken cancellationToken = default)
    {
        if (!Database.IsRelational())
        {
            if (await IdempotencyRecords.AnyAsync(r => r.UserId == record.UserId && r.Scope == record.Scope && r.Key == record.Key, cancellationToken))
                return false;

            IdempotencyRecords.Add(record);
            await base.SaveChangesAsync(cancellationToken);
            Entry(record).State = EntityState.Detached;
            return true;
        }

        var inserted = await Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO idempotency_records (id, user_id, scope, key, request_hash, resource_id, created_at)
            VALUES ({record.Id}, {record.UserId}, {record.Scope}, {record.Key}, {record.RequestHash}, NULL, {record.CreatedAt})
            ON CONFLICT (user_id, scope, key) DO NOTHING
            """, cancellationToken);

        return inserted == 1;
    }

    public void AttachExisting<TEntity>(TEntity entity) where TEntity : class => Attach(entity).State = EntityState.Unchanged;

    public void ExpectVersion(TaskItem task, uint version) => Entry(task).Property(t => t.Version).OriginalValue = version;

    private List<INotification> CollectDomainEvents()
    {
        var entities = ChangeTracker.Entries<BaseEntity>().Select(e => e.Entity).Where(e => e.DomainEvents.Count > 0).ToList();
        var events = entities.SelectMany(e => e.DomainEvents).ToList();
        foreach (var entity in entities)
            entity.ClearDomainEvents();
        return events;
    }

    private async Task DispatchAsync(List<INotification> events, CancellationToken cancellationToken)
    {
        if (_mediator is null)
            return;

        foreach (var domainEvent in events)
            await _mediator.PublishEvent(domainEvent, cancellationToken);
    }
}
