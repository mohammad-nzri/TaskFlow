using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Caching;
using TaskFlow.Application.Common;
using TaskFlow.Application.Features.Labels;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Security;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Application.Features.Tasks.Queries;

/// <summary>
/// The whole board of a project: columns in order, each with its cards in order.
/// </summary>
public sealed record GetBoardQuery(Guid WorkspaceId, Guid ProjectId) : IRequest<BoardDto>;

internal sealed class GetBoardQueryHandler : IRequestHandler<GetBoardQuery, BoardDto>
{
    private readonly IAppDbContext _db;
    private readonly IAccessControl _access;
    private readonly ICacheBase _cache;
    private readonly TaskReader _reader;
    private readonly CacheOptions _options;

    public GetBoardQueryHandler(IAppDbContext db, IAccessControl access, ICacheBase cache, TaskReader reader, IOptions<CacheOptions> options)
    {
        _db = db;
        _access = access;
        _cache = cache;
        _reader = reader;
        _options = options.Value;
    }

    public async Task<BoardDto> Handle(GetBoardQuery request, CancellationToken cancellationToken)
    {
        // Access is checked on every call; only the board content is shared through the cache.
        var access = await _access.DemandProjectAsync(request.WorkspaceId, request.ProjectId, ProjectPermissions.Read, cancellationToken);

        var board = await _cache.GetAsync(
            CacheKeys.Board(request.WorkspaceId, request.ProjectId),
            () => LoadAsync(request.ProjectId, cancellationToken),
            TimeSpan.FromMinutes(_options.BoardMinutes),
            cancellationToken);

        return board with { MyRole = access.Role };
    }

    private async Task<BoardDto> LoadAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await _db.Projects.AsNoTracking().FirstAsync(p => p.Id == projectId, cancellationToken);
        var columns = await _db.BoardColumns.AsNoTracking()
            .Where(c => c.ProjectId == projectId)
            .OrderBy(c => c.Position).ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);

        var tasks = await _db.Tasks.AsNoTracking()
            .Where(t => t.ProjectId == projectId)
            .OrderBy(t => t.Position).ThenBy(t => t.Id)
            .Select(t => new
            {
                t.Id,
                t.ColumnId,
                t.Number,
                t.Title,
                t.Priority,
                t.DueDate,
                t.AssigneeId,
                t.CommentCount,
                t.Position,
                t.Version,
                Labels = t.Labels.Select(l => l.LabelId).ToList(),
                ChecklistDone = t.Checklist.Count(c => c.IsDone),
                ChecklistTotal = t.Checklist.Count
            })
            .ToListAsync(cancellationToken);

        var users = await _reader.UsersAsync(tasks.Select(t => t.AssigneeId), cancellationToken);
        var labels = await _reader.LabelsAsync(tasks.SelectMany(t => t.Labels), cancellationToken);

        var cards = tasks.ToLookup(t => t.ColumnId, t => new TaskCardDto(
            t.Id,
            $"{project.Key}-{t.Number}",
            t.Title,
            t.Priority,
            t.DueDate,
            t.AssigneeId is { } a ? users.GetValueOrDefault(a) : null,
            t.Labels.Where(labels.ContainsKey).Select(id => labels[id]).OrderBy(l => l.Name).ToList<LabelDto>(),
            t.ChecklistDone,
            t.ChecklistTotal,
            t.CommentCount,
            t.Position,
            t.Version));

        return new BoardDto(project.Id, project.Name, project.Key, project.Color, project.IsArchived,
            columns.Select(c => new BoardColumnDto(c.Id, c.Name, c.Category, c.Position, cards[c.Id].ToList())).ToList());
    }
}
