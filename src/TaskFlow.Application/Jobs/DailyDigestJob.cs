using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Features.Notifications;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;

namespace TaskFlow.Application.Jobs;

/// <summary>
/// Once a day, tells every user with open assigned work how much is open, overdue and due today, per
/// workspace. Users with nothing open get nothing.
/// </summary>
public sealed class DailyDigestJob
{
    private readonly IAppDbContext _db;
    private readonly INotificationSender _sender;
    private readonly TimeProvider _clock;
    private readonly ILogger<DailyDigestJob> _logger;

    public DailyDigestJob(IAppDbContext db, INotificationSender sender, TimeProvider clock, ILogger<DailyDigestJob> logger)
    {
        _db = db;
        _sender = sender;
        _clock = clock;
        _logger = logger;
    }

    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow();
        var startOfDay = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var endOfDay = startOfDay.AddDays(1);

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
            .ToListAsync(cancellationToken);

        var notifications = rows
            .OrderBy(r => r.UserId).ThenBy(r => r.WorkspaceId)
            .Select(r => new Notification(r.UserId, r.WorkspaceId, NotificationType.DailyDigest,
                $"Your day: {r.Open} open task{(r.Open == 1 ? "" : "s")}",
                $"{r.Overdue} overdue, {r.DueToday} due today.", now))
            .ToList();

        foreach (var chunk in notifications.Chunk(500))
            await _sender.SendAsync(chunk, cancellationToken);

        _logger.LogInformation("Sent {Count} daily digests", notifications.Count);
        return notifications.Count;
    }
}
