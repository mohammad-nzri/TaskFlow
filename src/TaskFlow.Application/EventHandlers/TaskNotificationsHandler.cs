using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Features.Comments;
using TaskFlow.Application.Features.Notifications;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Events;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Application.EventHandlers;

/// <summary>
/// Turns task events into inbox notifications. People are never notified about their own actions.
/// </summary>
/// <remarks>
/// Comments notify the assignee, the reporter and anyone mentioned with <c>@FirstName</c> or
/// <c>@FullNameWithoutSpaces</c>, as long as the mentioned member can see the project.
/// </remarks>
internal sealed partial class TaskNotificationsHandler :
    INotificationHandler<TaskAssignedEvent>,
    INotificationHandler<CommentAddedEvent>
{
    private const int MaxMentions = 10;

    private readonly IAppDbContext _db;
    private readonly INotificationSender _sender;
    private readonly IAccessControl _access;
    private readonly TimeProvider _clock;

    public TaskNotificationsHandler(IAppDbContext db, INotificationSender sender, IAccessControl access, TimeProvider clock)
    {
        _db = db;
        _sender = sender;
        _access = access;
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
        var mentioned = body is null ? [] : await MentionedMembersAsync(e.WorkspaceId, e.ProjectId, body, cancellationToken);
        var recipients = new[] { context.AssigneeId, context.ReporterId }
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Concat(mentioned)
            .Where(id => id != e.AuthorId)
            .Distinct();

        var now = _clock.GetUtcNow();
        await _sender.SendAsync(
            recipients.Select(userId => new Notification(userId, e.WorkspaceId, NotificationType.CommentAdded,
                $"{context.ActorName} commented on {context.Key}", body is null ? null : CommentService.Excerpt(body), now, e.ProjectId, e.TaskId)).ToList(),
            cancellationToken);
    }

    private async Task<IReadOnlyList<Guid>> MentionedMembersAsync(Guid workspaceId, Guid projectId, string body, CancellationToken cancellationToken)
    {
        var handles = MentionPattern().Matches(body)
            .Select(m => m.Groups[1].Value.ToLowerInvariant())
            .Distinct()
            .Take(MaxMentions)
            .ToHashSet();

        if (handles.Count == 0)
            return [];

        var members = await _db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.WorkspaceId == workspaceId)
            .Join(_db.Users, m => m.UserId, u => u.Id, (m, u) => new { u.Id, u.DisplayName })
            .ToListAsync(cancellationToken);

        var result = new List<Guid>();
        foreach (var member in members)
        {
            var name = member.DisplayName.ToLowerInvariant();
            var first = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
            if (!handles.Contains(first) && !handles.Contains(name.Replace(" ", string.Empty, StringComparison.Ordinal)))
                continue;

            if (await _access.GetProjectAccessAsync(workspaceId, projectId, member.Id, cancellationToken) is not null)
                result.Add(member.Id);
        }

        return result;
    }

    [GeneratedRegex(@"(?<![\w@])@([\p{L}\p{N}._-]{2,40})", RegexOptions.CultureInvariant)]
    private static partial Regex MentionPattern();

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
