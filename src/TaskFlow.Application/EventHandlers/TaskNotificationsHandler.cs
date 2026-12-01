using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Features.Comments;
using TaskFlow.Application.Features.Notifications;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Events;
using TaskFlow.Domain.Security;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Application.EventHandlers;

/// <summary>
/// Turns task events into inbox notifications. People are never notified about their own actions.
/// </summary>
/// <remarks>
/// Comments notify the assignee, the reporter and anyone mentioned with <c>@FirstName</c> or
/// <c>@FullNameWithoutSpaces</c>. Only people who can currently see the project are notified: an
/// assignee or reporter who was removed from the workspace or the project gets nothing.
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
        if (context is null || !await CanSeeProjectAsync(e.WorkspaceId, e.ProjectId, assigneeId, cancellationToken))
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
        var candidates = new[] { context.AssigneeId, context.ReporterId }
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .Concat(body is null || !body.Contains('@') ? [] : MentionedMembers(await WorkspaceMembersAsync(e.WorkspaceId, cancellationToken), body))
            .Where(id => id != e.AuthorId)
            .Distinct()
            .ToList();

        var recipients = new List<Guid>();
        foreach (var userId in candidates)
        {
            if (await CanSeeProjectAsync(e.WorkspaceId, e.ProjectId, userId, cancellationToken))
                recipients.Add(userId);
        }

        var now = _clock.GetUtcNow();
        await _sender.SendAsync(
            recipients.Select(userId => new Notification(userId, e.WorkspaceId, NotificationType.CommentAdded,
                $"{context.ActorName} commented on {context.Key}", body is null ? null : CommentService.Excerpt(body), now, e.ProjectId, e.TaskId)).ToList(),
            cancellationToken);
    }

    private async Task<bool> CanSeeProjectAsync(Guid workspaceId, Guid projectId, Guid userId, CancellationToken cancellationToken) =>
        await _access.GetProjectAccessAsync(workspaceId, projectId, userId, cancellationToken) is { } access
        && access.Can(ProjectPermissions.Read);

    private async Task<IReadOnlyList<(Guid Id, string DisplayName)>> WorkspaceMembersAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        (await _db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.WorkspaceId == workspaceId)
            .Join(_db.Users, m => m.UserId, u => u.Id, (m, u) => new { u.Id, u.DisplayName })
            .ToListAsync(cancellationToken))
        .Select(m => (m.Id, m.DisplayName))
        .ToList();

    private static IEnumerable<Guid> MentionedMembers(IReadOnlyList<(Guid Id, string DisplayName)> members, string body)
    {
        var handles = MentionPattern().Matches(body)
            .Select(m => m.Groups[1].Value.ToLowerInvariant())
            .Distinct()
            .Take(MaxMentions)
            .ToHashSet();

        if (handles.Count == 0)
            yield break;

        foreach (var member in members)
        {
            var name = member.DisplayName.ToLowerInvariant();
            var first = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
            if (handles.Contains(first) || handles.Contains(name.Replace(" ", string.Empty, StringComparison.Ordinal)))
                yield return member.Id;
        }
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
