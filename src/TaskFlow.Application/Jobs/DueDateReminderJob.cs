using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Features.Notifications;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Security;

namespace TaskFlow.Application.Jobs;

/// <summary>
/// Reminds assignees about open tasks that are due within <see cref="Window"/>. Each task is claimed
/// with a conditional update before the notification is created, so overlapping runs (or two servers)
/// never remind twice. Assignees who can no longer see the project (removed from the workspace, or
/// from a private project) are not reminded; the task is still marked so it is not looked at again.
/// </summary>
public sealed class DueDateReminderJob
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);
    public const int BatchSize = 200;

    private readonly IAppDbContext _db;
    private readonly INotificationSender _sender;
    private readonly IAccessControl _access;
    private readonly TimeProvider _clock;
    private readonly ILogger<DueDateReminderJob> _logger;

    public DueDateReminderJob(IAppDbContext db, INotificationSender sender, IAccessControl access, TimeProvider clock, ILogger<DueDateReminderJob> logger)
    {
        _db = db;
        _sender = sender;
        _access = access;
        _clock = clock;
        _logger = logger;
    }

    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow();
        var horizon = now.Add(Window);
        var sent = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            var due = await _db.Tasks.AsNoTracking()
                .Where(t => t.AssigneeId != null
                    && t.CompletedAt == null
                    && t.ReminderSentAt == null
                    && t.DueDate != null && t.DueDate <= horizon
                    && !_db.Projects.Any(p => p.Id == t.ProjectId && p.IsArchived))
                .OrderBy(t => t.DueDate).ThenBy(t => t.Id)
                .Take(BatchSize)
                .Select(t => new
                {
                    t.Id,
                    t.WorkspaceId,
                    t.ProjectId,
                    t.AssigneeId,
                    t.Title,
                    t.DueDate,
                    Key = _db.Projects.Where(p => p.Id == t.ProjectId).Select(p => p.Key).First() + "-" + t.Number
                })
                .ToListAsync(cancellationToken);

            if (due.Count == 0)
                break;

            var notifications = new List<Notification>();
            foreach (var task in due)
            {
                var claimed = await _db.Tasks
                    .Where(t => t.Id == task.Id && t.ReminderSentAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.ReminderSentAt, now), cancellationToken);

                if (claimed == 0)
                    continue;

                var access = await _access.GetProjectAccessAsync(task.WorkspaceId, task.ProjectId, task.AssigneeId!.Value, cancellationToken);
                if (access is null || !access.Can(ProjectPermissions.Read))
                    continue;

                var title = task.DueDate < now ? $"{task.Key} is overdue" : $"{task.Key} is due soon";
                notifications.Add(new Notification(task.AssigneeId!.Value, task.WorkspaceId, NotificationType.TaskDueSoon, title,
                    $"{task.Title} (due {task.DueDate:yyyy-MM-dd HH:mm} UTC)", now, task.ProjectId, task.Id));
            }

            await _sender.SendAsync(notifications, cancellationToken);
            sent += notifications.Count;

            if (due.Count < BatchSize)
                break;
        }

        if (sent > 0)
            _logger.LogInformation("Sent {Count} due-date reminders", sent);
        return sent;
    }
}
