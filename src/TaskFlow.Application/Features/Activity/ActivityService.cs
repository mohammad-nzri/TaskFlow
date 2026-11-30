using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Features.Auth;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Exceptions;
using TaskFlow.Domain.Security;
using TaskFlow.SharedKernel.Paging;

namespace TaskFlow.Application.Features.Activity;

public sealed record ActivityDto(Guid Id, ActivityType Type, UserSummaryDto? Actor, Guid ProjectId, Guid? TaskId, IReadOnlyDictionary<string, string?> Data, DateTimeOffset CreatedAt);

public interface IActivityService
{
    Task<CursorPage<ActivityDto>> ForTaskAsync(Guid workspaceId, Guid taskId, string? cursor, int limit, CancellationToken cancellationToken = default);

    Task<CursorPage<ActivityDto>> ForProjectAsync(Guid workspaceId, Guid projectId, string? cursor, int limit, CancellationToken cancellationToken = default);
}

/// <summary>
/// History feeds, newest first, with keyset pagination.
/// </summary>
internal sealed class ActivityService : IActivityService
{
    private readonly IAppDbContext _db;
    private readonly IAccessControl _access;

    public ActivityService(IAppDbContext db, IAccessControl access)
    {
        _db = db;
        _access = access;
    }

    public async Task<CursorPage<ActivityDto>> ForTaskAsync(Guid workspaceId, Guid taskId, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var projectId = await _db.Tasks.AsNoTracking()
            .Where(t => t.Id == taskId && t.WorkspaceId == workspaceId)
            .Select(t => (Guid?)t.ProjectId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Task", taskId);

        await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Read, cancellationToken);
        return await PageAsync(_db.Activities.AsNoTracking().Where(a => a.ProjectId == projectId && a.TaskId == taskId), cursor, limit, cancellationToken);
    }

    public async Task<CursorPage<ActivityDto>> ForProjectAsync(Guid workspaceId, Guid projectId, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Read, cancellationToken);
        return await PageAsync(_db.Activities.AsNoTracking().Where(a => a.WorkspaceId == workspaceId && a.ProjectId == projectId), cursor, limit, cancellationToken);
    }

    private async Task<CursorPage<ActivityDto>> PageAsync(IQueryable<ActivityEntry> query, string? cursor, int limit, CancellationToken cancellationToken)
    {
        limit = limit <= 0 ? 20 : Math.Min(limit, 100);
        if (cursor is not null)
        {
            if (!TimeCursor.TryDecode(cursor, out var after))
                throw new DomainException("invalid_cursor", "The cursor is not valid.");
            query = query.Where(a => a.CreatedAt < after.CreatedAt || (a.CreatedAt == after.CreatedAt && a.Id.CompareTo(after.Id) < 0));
        }

        var rows = await query.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id).Take(limit + 1).ToListAsync(cancellationToken);
        var page = rows.Take(limit).ToList();

        var actorIds = page.Select(a => a.ActorId).Distinct().ToList();
        var actors = await _db.Users.AsNoTracking().Where(u => actorIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new UserSummaryDto(u.Id, u.DisplayName, u.AvatarColor), cancellationToken);

        var next = rows.Count > limit ? new TimeCursor(page[^1].CreatedAt, page[^1].Id).Encode() : null;
        return new CursorPage<ActivityDto>(
            page.Select(a => new ActivityDto(a.Id, a.Type, actors.GetValueOrDefault(a.ActorId), a.ProjectId, a.TaskId, a.Data, a.CreatedAt)).ToList(),
            next);
    }
}
