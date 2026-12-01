using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Common;
using TaskFlow.Application.Features.Auth;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Events;
using TaskFlow.Domain.Exceptions;
using TaskFlow.Domain.Security;
using TaskFlow.SharedKernel.Mediator;
using TaskFlow.SharedKernel.Paging;

namespace TaskFlow.Application.Features.Comments;

public sealed record SaveCommentRequest(string Body);

public sealed record CommentDto(Guid Id, Guid TaskId, UserSummaryDto? Author, string Body, DateTimeOffset CreatedAt, DateTimeOffset? EditedAt);

public sealed class SaveCommentRequestValidator : AbstractValidator<SaveCommentRequest>
{
    public SaveCommentRequestValidator()
    {
        RuleFor(x => x.Body).NotEmpty().MaximumLength(5000);
    }
}

public interface ICommentService
{
    Task<CursorPage<CommentDto>> ListAsync(Guid workspaceId, Guid taskId, string? cursor, int limit, CancellationToken cancellationToken = default);

    Task<CommentDto> AddAsync(Guid workspaceId, Guid taskId, SaveCommentRequest request, CancellationToken cancellationToken = default);

    Task<CommentDto> EditAsync(Guid workspaceId, Guid taskId, Guid commentId, SaveCommentRequest request, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid workspaceId, Guid taskId, Guid commentId, CancellationToken cancellationToken = default);
}

internal sealed class CommentService : ICommentService
{
    private readonly IAppDbContext _db;
    private readonly IAccessControl _access;
    private readonly ICurrentUser _currentUser;
    private readonly IMediator _mediator;
    private readonly TimeProvider _clock;
    private readonly IValidator<SaveCommentRequest> _validator;

    public CommentService(IAppDbContext db, IAccessControl access, ICurrentUser currentUser, IMediator mediator, TimeProvider clock, IValidator<SaveCommentRequest> validator)
    {
        _db = db;
        _access = access;
        _currentUser = currentUser;
        _mediator = mediator;
        _clock = clock;
        _validator = validator;
    }

    /// <summary>
    /// Oldest first, like a conversation. The cursor points past the last comment returned.
    /// </summary>
    public async Task<CursorPage<CommentDto>> ListAsync(Guid workspaceId, Guid taskId, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var task = await LoadTaskAsync(workspaceId, taskId, ProjectPermissions.Read, cancellationToken);
        limit = limit <= 0 ? 20 : Math.Min(limit, 100);

        var query = _db.Comments.AsNoTracking().Where(c => c.TaskId == task.Id);
        if (cursor is not null)
        {
            if (!TimeCursor.TryDecode(cursor, out var after))
                throw new DomainException("invalid_cursor", "The cursor is not valid.");
            query = query.Where(c => c.CreatedAt > after.CreatedAt || (c.CreatedAt == after.CreatedAt && c.Id.CompareTo(after.Id) > 0));
        }

        var rows = await query.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).Take(limit + 1).ToListAsync(cancellationToken);
        var page = rows.Take(limit).ToList();
        var authors = await AuthorsAsync(page.Select(c => c.AuthorId), cancellationToken);
        var next = rows.Count > limit ? new TimeCursor(page[^1].CreatedAt, page[^1].Id).Encode() : null;

        return new CursorPage<CommentDto>(page.Select(c => ToDto(c, authors)).ToList(), next);
    }

    public async Task<CommentDto> AddAsync(Guid workspaceId, Guid taskId, SaveCommentRequest request, CancellationToken cancellationToken = default)
    {
        await _validator.EnsureValidAsync(request, cancellationToken);
        var task = await LoadTaskAsync(workspaceId, taskId, ProjectPermissions.Comment, cancellationToken, tracking: true);
        var userId = _currentUser.RequireUserId();
        var now = _clock.GetUtcNow();

        var comment = new Comment(workspaceId, task.ProjectId, task.Id, userId, request.Body, now);
        _db.Comments.Add(comment);
        task.IncrementCommentCount();
        _db.Activities.Add(new ActivityEntry(workspaceId, task.ProjectId, task.Id, userId, ActivityType.CommentAdded, now,
            new Dictionary<string, string?> { ["commentId"] = comment.Id.ToString(), ["excerpt"] = Excerpt(comment.Body) }));

        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(comment, await AuthorsAsync([userId], cancellationToken));
    }

    public async Task<CommentDto> EditAsync(Guid workspaceId, Guid taskId, Guid commentId, SaveCommentRequest request, CancellationToken cancellationToken = default)
    {
        await _validator.EnsureValidAsync(request, cancellationToken);
        await LoadTaskAsync(workspaceId, taskId, ProjectPermissions.Comment, cancellationToken);
        var userId = _currentUser.RequireUserId();

        var comment = await FindAsync(workspaceId, taskId, commentId, cancellationToken);
        if (comment.AuthorId != userId)
            throw new ForbiddenException("Only the author can edit a comment.");

        comment.Edit(request.Body, _clock.GetUtcNow());
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(comment, await AuthorsAsync([userId], cancellationToken));
    }

    public async Task DeleteAsync(Guid workspaceId, Guid taskId, Guid commentId, CancellationToken cancellationToken = default)
    {
        var task = await LoadTaskAsync(workspaceId, taskId, ProjectPermissions.Read, cancellationToken, tracking: true);
        var userId = _currentUser.RequireUserId();
        var comment = await FindAsync(workspaceId, taskId, commentId, cancellationToken);

        if (comment.AuthorId == userId)
        {
            // Authors need the same right they needed to write the comment. That also refuses
            // changes to archived projects (project_archived).
            await _access.DemandProjectAsync(workspaceId, task.ProjectId, ProjectPermissions.Comment, cancellationToken);
        }
        else
        {
            // Moderation: project managers may remove other people's comments.
            var access = await _access.DemandProjectAsync(workspaceId, task.ProjectId, ProjectPermissions.Read, cancellationToken);
            if (!access.Can(ProjectPermissions.Manage))
                throw new ForbiddenException("Only the author or a project manager can delete a comment.");
        }

        _db.Comments.Remove(comment);
        task.DecrementCommentCount();
        await _db.SaveChangesAsync(cancellationToken);
        await _mediator.Publish(new BoardChangedEvent(workspaceId, task.ProjectId), cancellationToken);
    }

    private async Task<TaskItem> LoadTaskAsync(Guid workspaceId, Guid taskId, string permission, CancellationToken cancellationToken, bool tracking = false)
    {
        var query = _db.Tasks.Where(t => t.Id == taskId && t.WorkspaceId == workspaceId);
        if (!tracking)
            query = query.AsNoTracking();

        var task = await query.FirstOrDefaultAsync(cancellationToken) ?? throw new NotFoundException("Task", taskId);
        await _access.DemandProjectAsync(workspaceId, task.ProjectId, permission, cancellationToken);
        return task;
    }

    private async Task<Comment> FindAsync(Guid workspaceId, Guid taskId, Guid commentId, CancellationToken cancellationToken) =>
        await _db.Comments.FirstOrDefaultAsync(c => c.Id == commentId && c.TaskId == taskId && c.WorkspaceId == workspaceId, cancellationToken)
        ?? throw new NotFoundException("Comment", commentId);

    private async Task<Dictionary<Guid, UserSummaryDto>> AuthorsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var distinct = ids.Distinct().ToList();
        return await _db.Users.AsNoTracking().Where(u => distinct.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new UserSummaryDto(u.Id, u.DisplayName, u.AvatarColor), cancellationToken);
    }

    internal static string Excerpt(string body) => body.Length <= 120 ? body : string.Concat(body.AsSpan(0, 117), "...");

    private static CommentDto ToDto(Comment c, IReadOnlyDictionary<Guid, UserSummaryDto> authors) =>
        new(c.Id, c.TaskId, authors.GetValueOrDefault(c.AuthorId), c.Body, c.CreatedAt, c.EditedAt);
}
