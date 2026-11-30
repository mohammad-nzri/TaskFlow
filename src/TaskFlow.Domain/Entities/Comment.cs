using TaskFlow.Domain.Common;
using TaskFlow.Domain.Events;

namespace TaskFlow.Domain.Entities;

public sealed class Comment : BaseEntity, IWorkspaceScoped, IAuditable
{
    private Comment()
    {
    }

    public Comment(Guid workspaceId, Guid projectId, Guid taskId, Guid authorId, string body, DateTimeOffset createdAt)
    {
        WorkspaceId = workspaceId;
        ProjectId = projectId;
        TaskId = taskId;
        AuthorId = authorId;
        Body = body.Trim();
        CreatedAt = createdAt;
        Raise(new CommentAddedEvent(workspaceId, projectId, taskId, Id, authorId));
    }

    public Guid WorkspaceId { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid TaskId { get; private set; }

    public Guid AuthorId { get; private set; }

    public string Body { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? EditedAt { get; private set; }

    public void Edit(string body, DateTimeOffset now)
    {
        Body = body.Trim();
        EditedAt = now;
    }
}
