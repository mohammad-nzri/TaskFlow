using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Features.Auth;
using TaskFlow.Application.Features.Labels;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Exceptions;

namespace TaskFlow.Application.Features.Tasks;

/// <summary>
/// Loads tasks together with the users, labels and columns they reference, in a fixed number of queries.
/// </summary>
internal sealed class TaskReader
{
    private readonly IAppDbContext _db;

    public TaskReader(IAppDbContext db)
    {
        _db = db;
    }

    public async Task<TaskItem> FindAsync(Guid workspaceId, Guid taskId, CancellationToken cancellationToken, bool tracking = true)
    {
        var query = _db.Tasks.Include(t => t.Labels).Include(t => t.Checklist)
            .Where(t => t.Id == taskId && t.WorkspaceId == workspaceId);
        if (!tracking)
            query = query.AsNoTracking();

        return await query.FirstOrDefaultAsync(cancellationToken) ?? throw new NotFoundException("Task", taskId);
    }

    public async Task<TaskDetailsDto> DetailsAsync(Guid workspaceId, Guid taskId, CancellationToken cancellationToken)
    {
        var task = await FindAsync(workspaceId, taskId, cancellationToken, tracking: false);
        return await DetailsAsync(task, cancellationToken);
    }

    public async Task<TaskDetailsDto> DetailsAsync(TaskItem task, CancellationToken cancellationToken)
    {
        var project = await _db.Projects.AsNoTracking().Where(p => p.Id == task.ProjectId).Select(p => new { p.Key }).FirstAsync(cancellationToken);
        var column = await _db.BoardColumns.AsNoTracking().FirstAsync(c => c.Id == task.ColumnId, cancellationToken);
        var users = await UsersAsync([task.AssigneeId, task.ReporterId], cancellationToken);
        var labels = await LabelsAsync(task.Labels.Select(l => l.LabelId), cancellationToken);

        return new TaskDetailsDto(
            task.Id,
            task.WorkspaceId,
            task.ProjectId,
            task.DisplayKey(project.Key),
            task.Number,
            task.Title,
            task.Description,
            task.Priority,
            task.DueDate,
            column.Id,
            column.Name,
            column.Category,
            task.AssigneeId is { } a && users.TryGetValue(a, out var assignee) ? assignee : null,
            users.GetValueOrDefault(task.ReporterId),
            task.Labels.Where(l => labels.ContainsKey(l.LabelId)).Select(l => labels[l.LabelId]).OrderBy(l => l.Name).ToList(),
            task.Checklist.OrderBy(c => c.Position).Select(c => new ChecklistItemDto(c.Id, c.Text, c.IsDone, c.Position)).ToList(),
            task.CommentCount,
            task.CompletedAt,
            task.CreatedAt,
            task.UpdatedAt,
            task.Version);
    }

    public async Task<Dictionary<Guid, UserSummaryDto>> UsersAsync(IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var distinct = ids.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        if (distinct.Count == 0)
            return [];

        return await _db.Users.AsNoTracking()
            .Where(u => distinct.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new UserSummaryDto(u.Id, u.DisplayName, u.AvatarColor), cancellationToken);
    }

    public async Task<Dictionary<Guid, LabelDto>> LabelsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var distinct = ids.Distinct().ToList();
        if (distinct.Count == 0)
            return [];

        return await _db.Labels.AsNoTracking()
            .Where(l => distinct.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => new LabelDto(l.Id, l.Name, l.Color), cancellationToken);
    }
}
