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
/// with a conditional update, so overlapping runs (or two servers) never remind twice. The claims and
/// the notifications of a batch are saved in one transaction: if saving fails, the tasks stay unmarked
/// and the next run tries again. Live pushes go out only after the commit. Assignees who can no longer see the project (removed from the workspace, or
/// from a private project) are not reminded; the task is still marked so it is not looked at again.
/// </summary>
public sealed class DueDateReminderJob
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);
    public const int BatchSize = 200;

    private readonly IAppDbContext _db;
    private readonly IRealtimeNotifier _realtime;
    private readonly IAccessControl _access;
    private readonly TimeProvider _clock;
    private readonly ILogger<DueDateReminderJob> _logger;

    public DueDateReminderJob(IAppDbContext db, IRealtimeNotifier realtime, IAccessControl access, TimeProvider clock, ILogger<DueDateReminderJob> logger)
    {
        _db = db;
        _realtime = realtime;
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

            var notifications = await _db.InTransactionAsync(async ct =>
            {
                var batch = new List<Notification>();
                // Claims follow the query order, so parallel runs take row locks in the same order.
                foreach (var task in due)
                {
                    var claimed = await _db.Tasks
                        .Where(t => t.Id == task.Id && t.ReminderSentAt == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(t => t.ReminderSentAt, now), ct);

                    if (claimed == 0)
                        continue;

                    var access = await _access.GetProjectAccessAsync(task.WorkspaceId, task.ProjectId, task.AssigneeId!.Value, ct);
                    if (access is null || !access.Can(ProjectPermissions.Read))
                        continue;

                    var title = task.DueDate < now ? $"{task.Key} is overdue" : $"{task.Key} is due soon";
                    batch.Add(new Notification(task.AssigneeId!.Value, task.WorkspaceId, NotificationType.TaskDueSoon, title,
                        $"{task.Title} (due {task.DueDate:yyyy-MM-dd HH:mm} UTC)", now, task.ProjectId, task.Id));
                }

                if (batch.Count > 0)
                {
                    _db.Notifications.AddRange(batch);
                    await _db.SaveChangesAsync(ct);
                }

                return batch;
            }, cancellationToken);

            foreach (var notification in notifications)
                await _realtime.ToUsersAsync([notification.UserId], NotificationSender.EventName, notification.ToDto(), cancellationToken);
            sent += notifications.Count;

            if (due.Count < BatchSize)
                break;
        }

        if (sent > 0)
            _logger.LogInformation("Sent {Count} due-date reminders", sent);
        return sent;
    }
}
