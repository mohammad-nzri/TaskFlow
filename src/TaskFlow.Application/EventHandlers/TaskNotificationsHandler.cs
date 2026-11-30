using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Features.Comments;
using TaskFlow.Application.Features.Notifications;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Events;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Application.EventHandlers;

/// <summary>
/// Turns task events into inbox notifications. People are never notified about their own actions.
/// </summary>
internal sealed class TaskNotificationsHandler :
    INotificationHandler<TaskAssignedEvent>,
    INotificationHandler<CommentAddedEvent>
{
    private readonly IAppDbContext _db;
    private readonly INotificationSender _sender;
    private readonly TimeProvider _clock;

    public TaskNotificationsHandler(IAppDbContext db, INotificationSender sender, TimeProvider clock)
    {
        _db = db;
        _sender = sender;
        _clock = clock;
    }

    public async Task Handle(TaskAssignedEvent e, CancellationToken cancellationToken)
    {
        if (e.AssigneeId is not { } assigneeId || assigneeId == e.ActorId)
            return;

        var context = await LoadContextAsync(e.TaskId, e.ActorId, cancellationToken);
        if (context is null)
            return;

        await _sender.SendAsync(
            [new Notification(assigneeId, e.WorkspaceId, NotificationType.TaskAssigned,
                $"{context.ActorName} assigned you {context.Key}", context.Title, _clock.GetUtcNow(), e.ProjectId, e.TaskId)],
            cancellationToken);
    }

    public async Task Handle(CommentAddedEvent e, CancellationToken cancellationToken)
    {
        var context = await LoadContextAsync(e.TaskId, e.AuthorId, cancellationToken);
        if (context is null)
            return;

        var body = await _db.Comments.AsNoTracking().Where(c => c.Id == e.CommentId).Select(c => c.Body).FirstOrDefaultAsync(cancellationToken);
        var recipients = new[] { context.AssigneeId, context.ReporterId }
            .Where(id => id is not null && id != e.AuthorId)
            .Select(id => id!.Value)
            .Distinct();

        var now = _clock.GetUtcNow();
        await _sender.SendAsync(
            recipients.Select(userId => new Notification(userId, e.WorkspaceId, NotificationType.CommentAdded,
                $"{context.ActorName} commented on {context.Key}", body is null ? null : CommentService.Excerpt(body), now, e.ProjectId, e.TaskId)).ToList(),
            cancellationToken);
    }

    private async Task<TaskContext?> LoadContextAsync(Guid taskId, Guid actorId, CancellationToken cancellationToken)
    {
        var task = await _db.Tasks.AsNoTracking()
            .Where(t => t.Id == taskId)
            .Select(t => new
            {
                t.Title,
                t.Number,
                t.AssigneeId,
                t.ReporterId,
                Key = _db.Projects.Where(p => p.Id == t.ProjectId).Select(p => p.Key).First()
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (task is null)
            return null;

        var actorName = await _db.Users.AsNoTracking().Where(u => u.Id == actorId).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken) ?? "Someone";
        return new TaskContext($"{task.Key}-{task.Number}", task.Title, task.AssigneeId, task.ReporterId, actorName);
    }

    private sealed record TaskContext(string Key, string Title, Guid? AssigneeId, Guid ReporterId, string ActorName);
}
