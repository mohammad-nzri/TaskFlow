using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Exceptions;
using TaskFlow.SharedKernel.Paging;

namespace TaskFlow.Application.Features.Notifications;

public sealed record NotificationDto(Guid Id, NotificationType Type, string Title, string? Body, Guid? WorkspaceId, Guid? ProjectId, Guid? TaskId, bool IsRead, DateTimeOffset CreatedAt);

public sealed record UnreadCountDto(int Count);

/// <summary>
/// Stores notifications and pushes them to the recipients' open connections.
/// </summary>
public interface INotificationSender
{
    Task SendAsync(IReadOnlyCollection<Notification> notifications, CancellationToken cancellationToken = default);
}

public interface INotificationService
{
    Task<CursorPage<NotificationDto>> ListAsync(bool unreadOnly, string? cursor, int limit, CancellationToken cancellationToken = default);

    Task<UnreadCountDto> UnreadCountAsync(CancellationToken cancellationToken = default);

    Task MarkReadAsync(Guid notificationId, CancellationToken cancellationToken = default);

    Task<int> MarkAllReadAsync(CancellationToken cancellationToken = default);
}

internal sealed class NotificationSender : INotificationSender
{
    public const string EventName = "notification";

    private readonly IAppDbContext _db;
    private readonly IRealtimeNotifier _realtime;

    public NotificationSender(IAppDbContext db, IRealtimeNotifier realtime)
    {
        _db = db;
        _realtime = realtime;
    }

    public async Task SendAsync(IReadOnlyCollection<Notification> notifications, CancellationToken cancellationToken = default)
    {
        if (notifications.Count == 0)
            return;

        _db.Notifications.AddRange(notifications);
        await _db.SaveChangesAsync(cancellationToken);

        foreach (var notification in notifications)
            await _realtime.ToUsersAsync([notification.UserId], EventName, notification.ToDto(), cancellationToken);
    }
}

internal sealed class NotificationService : INotificationService
{
    public const int MaxLimit = 100;

    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _clock;

    public NotificationService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<CursorPage<NotificationDto>> ListAsync(bool unreadOnly, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var userId = _currentUser.RequireUserId();
        limit = limit <= 0 ? 20 : Math.Min(limit, MaxLimit);

        var query = _db.Notifications.AsNoTracking().Where(n => n.UserId == userId);
        if (unreadOnly)
            query = query.Where(n => n.ReadAt == null);

        if (cursor is not null)
        {
            if (!TimeCursor.TryDecode(cursor, out var after))
                throw new DomainException("invalid_cursor", "The cursor is not valid.");
            query = query.Where(n => n.CreatedAt < after.CreatedAt || (n.CreatedAt == after.CreatedAt && n.Id.CompareTo(after.Id) < 0));
        }

        var rows = await query.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Take(limit + 1).ToListAsync(cancellationToken);
        var next = rows.Count > limit ? new TimeCursor(rows[limit - 1].CreatedAt, rows[limit - 1].Id).Encode() : null;
        return new CursorPage<NotificationDto>(rows.Take(limit).Select(n => n.ToDto()).ToList(), next);
    }

    public async Task<UnreadCountDto> UnreadCountAsync(CancellationToken cancellationToken = default)
    {
        var userId = _currentUser.RequireUserId();
        return new UnreadCountDto(await _db.Notifications.CountAsync(n => n.UserId == userId && n.ReadAt == null, cancellationToken));
    }

    public async Task MarkReadAsync(Guid notificationId, CancellationToken cancellationToken = default)
    {
        var userId = _currentUser.RequireUserId();
        var notification = await _db.Notifications.FirstOrDefaultAsync(n => n.Id == notificationId && n.UserId == userId, cancellationToken)
            ?? throw new NotFoundException("Notification", notificationId);

        notification.MarkRead(_clock.GetUtcNow());
        await _db.SaveChangesAsync(cancellationToken);
    }

    public Task<int> MarkAllReadAsync(CancellationToken cancellationToken = default)
    {
        var userId = _currentUser.RequireUserId();
        var now = _clock.GetUtcNow();
        return _db.Notifications
            .Where(n => n.UserId == userId && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), cancellationToken);
    }
}

internal static class NotificationMappings
{
    public static NotificationDto ToDto(this Notification n) =>
        new(n.Id, n.Type, n.Title, n.Body, n.WorkspaceId, n.ProjectId, n.TaskId, n.IsRead, n.CreatedAt);
}
