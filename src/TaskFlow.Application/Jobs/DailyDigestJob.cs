using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Features.Notifications;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;

namespace TaskFlow.Application.Jobs;

/// <summary>
/// Once a day, tells every user with open assigned work how much is open, overdue and due today, per
/// workspace. Users with nothing open get nothing. The check for today's digests and the inserts run
/// under one named lock, so overlapping runs (or two servers) cannot both send.
/// </summary>
public sealed class DailyDigestJob
{
    private readonly IAppDbContext _db;
    private readonly IRealtimeNotifier _realtime;
    private readonly TimeProvider _clock;
    private readonly ILogger<DailyDigestJob> _logger;

    public DailyDigestJob(IAppDbContext db, IRealtimeNotifier realtime, TimeProvider clock, ILogger<DailyDigestJob> logger)
    {
        _db = db;
        _realtime = realtime;
        _clock = clock;
        _logger = logger;
    }

    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow();
        var startOfDay = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var endOfDay = startOfDay.AddDays(1);

        var notifications = await _db.InTransactionAsync(async ct =>
        {
            await _db.LockNamedAsync(nameof(DailyDigestJob), ct);

            // A digest per user and workspace, only for workspaces the user still belongs to, and only once
            // a day: a retried or manually triggered run skips people who already got today's digest.
            var rows = await _db.Tasks.AsNoTracking()
                .Where(t => t.AssigneeId != null && t.CompletedAt == null
                    && !_db.Projects.Any(p => p.Id == t.ProjectId && p.IsArchived)
                    && _db.WorkspaceMembers.Any(m => m.WorkspaceId == t.WorkspaceId && m.UserId == t.AssigneeId)
                    && !_db.Notifications.Any(n => n.UserId == t.AssigneeId && n.WorkspaceId == t.WorkspaceId
                        && n.Type == NotificationType.DailyDigest && n.CreatedAt >= startOfDay))
                .GroupBy(t => new { UserId = t.AssigneeId!.Value, t.WorkspaceId })
                .Select(g => new
                {
                    g.Key.UserId,
                    g.Key.WorkspaceId,
                    Open = g.Count(),
                    Overdue = g.Count(t => t.DueDate < now),
                    DueToday = g.Count(t => t.DueDate >= now && t.DueDate < endOfDay)
                })
                .ToListAsync(ct);

            var digests = rows
                .OrderBy(r => r.UserId).ThenBy(r => r.WorkspaceId)
                .Select(r => new Notification(r.UserId, r.WorkspaceId, NotificationType.DailyDigest,
                    $"Your day: {r.Open} open task{(r.Open == 1 ? "" : "s")}",
                    $"{r.Overdue} overdue, {r.DueToday} due today.", now))
                .ToList();

            _db.Notifications.AddRange(digests);
            await _db.SaveChangesAsync(ct);
            return digests;
        }, cancellationToken);

        foreach (var notification in notifications)
            await _realtime.ToUsersAsync([notification.UserId], NotificationSender.EventName, notification.ToDto(), cancellationToken);

        _logger.LogInformation("Sent {Count} daily digests", notifications.Count);
        return notifications.Count;
    }
}
