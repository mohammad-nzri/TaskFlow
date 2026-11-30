using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Features.Labels;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.SharedKernel.Mediator;
using TaskFlow.SharedKernel.Paging;

namespace TaskFlow.Application.Features.Tasks.Queries;

/// <summary>
/// Searches tasks across the projects of a workspace that the caller can see.
/// </summary>
public sealed record SearchTasksQuery(
    Guid WorkspaceId,
    Guid? ProjectId = null,
    Guid? AssigneeId = null,
    bool? Unassigned = null,
    bool AssignedToMe = false,
    ColumnCategory? Status = null,
    TaskPriority? Priority = null,
    Guid? LabelId = null,
    DateTimeOffset? DueFrom = null,
    DateTimeOffset? DueTo = null,
    bool Overdue = false,
    bool IncludeCompleted = true,
    string? Search = null,
    TaskSortField SortBy = TaskSortField.Created,
    bool Descending = true,
    int Page = 1,
    int PageSize = 20) : IRequest<PagedResult<TaskSummaryDto>>;

internal sealed class SearchTasksQueryHandler : IRequestHandler<SearchTasksQuery, PagedResult<TaskSummaryDto>>
{
    private readonly IAppDbContext _db;
    private readonly IAccessControl _access;
    private readonly ICurrentUser _currentUser;
    private readonly TaskReader _reader;
    private readonly TimeProvider _clock;

    public SearchTasksQueryHandler(IAppDbContext db, IAccessControl access, ICurrentUser currentUser, TaskReader reader, TimeProvider clock)
    {
        _db = db;
        _access = access;
        _currentUser = currentUser;
        _reader = reader;
        _clock = clock;
    }

    public async Task<PagedResult<TaskSummaryDto>> Handle(SearchTasksQuery request, CancellationToken cancellationToken)
    {
        await _access.DemandMemberAsync(request.WorkspaceId, cancellationToken);
        var userId = _currentUser.RequireUserId();

        var visible = await _access.GetVisibleProjectIdsAsync(request.WorkspaceId, userId, cancellationToken);
        if (request.ProjectId is { } projectId)
            visible = visible.Contains(projectId) ? [projectId] : [];

        if (visible.Count == 0)
            return PagedResult<TaskSummaryDto>.Empty(request.Page, request.PageSize);

        var query = Filter(_db.Tasks.AsNoTracking().Where(t => t.WorkspaceId == request.WorkspaceId && visible.Contains(t.ProjectId)), request, userId);

        var total = await query.LongCountAsync(cancellationToken);
        var rows = await Sort(query, request.SortBy, request.Descending)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(t => new
            {
                Task = t,
                Labels = t.Labels.Select(l => l.LabelId).ToList(),
                ProjectKey = _db.Projects.Where(p => p.Id == t.ProjectId).Select(p => p.Key).First(),
                Column = _db.BoardColumns.Where(c => c.Id == t.ColumnId).Select(c => new { c.Name, c.Category }).First()
            })
            .ToListAsync(cancellationToken);

        var users = await _reader.UsersAsync(rows.Select(r => r.Task.AssigneeId), cancellationToken);
        var labels = await _reader.LabelsAsync(rows.SelectMany(r => r.Labels), cancellationToken);

        var items = rows.Select(r => new TaskSummaryDto(
            r.Task.Id,
            r.Task.ProjectId,
            r.Task.DisplayKey(r.ProjectKey),
            r.Task.Title,
            r.Task.Priority,
            r.Task.DueDate,
            r.Task.ColumnId,
            r.Column.Name,
            r.Column.Category,
            r.Task.AssigneeId is { } a ? users.GetValueOrDefault(a) : null,
            r.Labels.Where(labels.ContainsKey).Select(id => labels[id]).OrderBy(l => l.Name).ToList<LabelDto>(),
            r.Task.CommentCount,
            r.Task.CreatedAt,
            r.Task.UpdatedAt,
            r.Task.Version)).ToList();

        return new PagedResult<TaskSummaryDto>(items, request.Page, request.PageSize, total);
    }

    private IQueryable<TaskItem> Filter(IQueryable<TaskItem> query, SearchTasksQuery request, Guid userId)
    {
        if (request.AssignedToMe)
            query = query.Where(t => t.AssigneeId == userId);
        else if (request.AssigneeId is { } assigneeId)
            query = query.Where(t => t.AssigneeId == assigneeId);
        else if (request.Unassigned == true)
            query = query.Where(t => t.AssigneeId == null);

        if (request.Status is { } status)
            query = query.Where(t => _db.BoardColumns.Any(c => c.Id == t.ColumnId && c.Category == status));

        if (!request.IncludeCompleted)
            query = query.Where(t => t.CompletedAt == null);

        if (request.Priority is { } priority)
            query = query.Where(t => t.Priority == priority);

        if (request.LabelId is { } labelId)
            query = query.Where(t => t.Labels.Any(l => l.LabelId == labelId));

        if (request.DueFrom is { } from)
            query = query.Where(t => t.DueDate >= from);

        if (request.DueTo is { } to)
            query = query.Where(t => t.DueDate <= to);

        if (request.Overdue)
        {
            var now = _clock.GetUtcNow();
            query = query.Where(t => t.DueDate < now && t.CompletedAt == null);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            // string.Contains becomes a LIKE with the term escaped by the provider.
            var term = request.Search.Trim();
            var lowered = term.ToLowerInvariant();
            var number = TryParseNumber(term);
            query = query.Where(t => t.Title.ToLower().Contains(lowered)
                || (t.Description != null && t.Description.ToLower().Contains(lowered))
                || (number != null && t.Number == number));
        }

        return query;
    }

    /// <summary>
    /// Every ordering ends with the id, so rows with equal sort values come back in the same order on
    /// every page and no row is skipped or repeated across pages.
    /// </summary>
    internal static IQueryable<TaskItem> Sort(IQueryable<TaskItem> query, TaskSortField field, bool descending) => (field, descending) switch
    {
        (TaskSortField.Updated, true) => query.OrderByDescending(t => t.UpdatedAt).ThenByDescending(t => t.Id),
        (TaskSortField.Updated, false) => query.OrderBy(t => t.UpdatedAt).ThenBy(t => t.Id),
        // Tasks without a due date go last in both directions.
        (TaskSortField.DueDate, true) => query.OrderBy(t => t.DueDate == null).ThenByDescending(t => t.DueDate).ThenByDescending(t => t.Id),
        (TaskSortField.DueDate, false) => query.OrderBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.Id),
        (TaskSortField.Priority, true) => query.OrderByDescending(t => t.Priority).ThenBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.Id),
        (TaskSortField.Priority, false) => query.OrderBy(t => t.Priority).ThenBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.Id),
        (TaskSortField.Title, true) => query.OrderByDescending(t => t.Title).ThenByDescending(t => t.Id),
        (TaskSortField.Title, false) => query.OrderBy(t => t.Title).ThenBy(t => t.Id),
        (TaskSortField.Number, true) => query.OrderByDescending(t => t.Number).ThenByDescending(t => t.Id),
        (TaskSortField.Number, false) => query.OrderBy(t => t.Number).ThenBy(t => t.Id),
        (_, true) => query.OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id),
        _ => query.OrderBy(t => t.CreatedAt).ThenBy(t => t.Id)
    };

    /// <summary>
    /// "42" or "WEB-42" searches by task number as well as by text.
    /// </summary>
    internal static int? TryParseNumber(string term)
    {
        var dash = term.LastIndexOf('-');
        var digits = dash >= 0 ? term[(dash + 1)..] : term;
        return int.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
    }
}
