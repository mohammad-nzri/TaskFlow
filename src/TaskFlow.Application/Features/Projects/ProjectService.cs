using FluentValidation;
using FluentValidation.Results;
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

namespace TaskFlow.Application.Features.Projects;

public interface IProjectService
{
    Task<PagedResult<ProjectDto>> ListAsync(Guid workspaceId, ProjectListQuery query, CancellationToken cancellationToken = default);

    Task<ProjectDto> GetAsync(Guid workspaceId, Guid projectId, CancellationToken cancellationToken = default);

    Task<ProjectDto> CreateAsync(Guid workspaceId, CreateProjectRequest request, CancellationToken cancellationToken = default);

    Task<ProjectDto> UpdateAsync(Guid workspaceId, Guid projectId, UpdateProjectRequest request, CancellationToken cancellationToken = default);

    Task<ProjectDto> SetArchivedAsync(Guid workspaceId, Guid projectId, bool archived, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid workspaceId, Guid projectId, CancellationToken cancellationToken = default);

    Task<ProjectAccessDto> GetAccessAsync(Guid workspaceId, Guid projectId, CancellationToken cancellationToken = default);

    Task<ProjectAccessDto> SetMemberAsync(Guid workspaceId, Guid projectId, Guid userId, SetProjectMemberRequest request, CancellationToken cancellationToken = default);

    Task<ProjectAccessDto> RemoveMemberAsync(Guid workspaceId, Guid projectId, Guid userId, CancellationToken cancellationToken = default);

    Task<ProjectAccessDto> SetTeamAsync(Guid workspaceId, Guid projectId, Guid teamId, SetProjectMemberRequest request, CancellationToken cancellationToken = default);

    Task<ProjectAccessDto> RemoveTeamAsync(Guid workspaceId, Guid projectId, Guid teamId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ColumnDto>> AddColumnAsync(Guid workspaceId, Guid projectId, SaveColumnRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ColumnDto>> UpdateColumnAsync(Guid workspaceId, Guid projectId, Guid columnId, SaveColumnRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ColumnDto>> MoveColumnAsync(Guid workspaceId, Guid projectId, Guid columnId, MoveColumnRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ColumnDto>> DeleteColumnAsync(Guid workspaceId, Guid projectId, Guid columnId, CancellationToken cancellationToken = default);
}

internal sealed class ProjectService : IProjectService
{
    public const int MaxColumns = 12;
    private const string DefaultColor = "#6366F1";

    private readonly IAppDbContext _db;
    private readonly IAccessControl _access;
    private readonly ICurrentUser _currentUser;
    private readonly IMediator _mediator;
    private readonly TimeProvider _clock;
    private readonly IValidator<CreateProjectRequest> _createValidator;
    private readonly IValidator<UpdateProjectRequest> _updateValidator;
    private readonly IValidator<SaveColumnRequest> _columnValidator;
    private readonly IValidator<SetProjectMemberRequest> _memberValidator;

    public ProjectService(
        IAppDbContext db,
        IAccessControl access,
        ICurrentUser currentUser,
        IMediator mediator,
        TimeProvider clock,
        IValidator<CreateProjectRequest> createValidator,
        IValidator<UpdateProjectRequest> updateValidator,
        IValidator<SaveColumnRequest> columnValidator,
        IValidator<SetProjectMemberRequest> memberValidator)
    {
        _db = db;
        _access = access;
        _currentUser = currentUser;
        _mediator = mediator;
        _clock = clock;
        _createValidator = createValidator;
        _updateValidator = updateValidator;
        _columnValidator = columnValidator;
        _memberValidator = memberValidator;
    }

    public async Task<PagedResult<ProjectDto>> ListAsync(Guid workspaceId, ProjectListQuery query, CancellationToken cancellationToken = default)
    {
        await _access.DemandMemberAsync(workspaceId, cancellationToken);
        var userId = _currentUser.RequireUserId();
        if (query.Page > PageLimits.MaxPage)
            throw new ValidationException([new ValidationFailure("page", $"Page must be at most {PageLimits.MaxPage}.")]);
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var visible = await _access.GetVisibleProjectIdsAsync(workspaceId, userId, cancellationToken);
        var projects = _db.Projects.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && visible.Contains(p.Id));

        if (!query.IncludeArchived)
            projects = projects.Where(p => !p.IsArchived);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToLowerInvariant();
            projects = projects.Where(p => p.Name.ToLower().Contains(term) || p.Key.ToLower().Contains(term));
        }

        var total = await projects.LongCountAsync(cancellationToken);
        var rows = await projects
            .OrderBy(p => p.IsArchived).ThenBy(p => p.Name).ThenBy(p => p.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new
            {
                Project = p,
                Open = _db.Tasks.Count(t => t.ProjectId == p.Id && t.CompletedAt == null),
                Total = _db.Tasks.Count(t => t.ProjectId == p.Id)
            })
            .ToListAsync(cancellationToken);

        var items = new List<ProjectDto>(rows.Count);
        foreach (var row in rows)
        {
            var access = await _access.GetProjectAccessAsync(workspaceId, row.Project.Id, userId, cancellationToken);
            items.Add(ToDto(row.Project, access?.Role ?? ProjectRole.Viewer, row.Open, row.Total));
        }

        return new PagedResult<ProjectDto>(items, page, pageSize, total);
    }

    public async Task<ProjectDto> GetAsync(Guid workspaceId, Guid projectId, CancellationToken cancellationToken = default)
    {
        var access = await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Read, cancellationToken);
        return await LoadDtoAsync(projectId, access.Role, cancellationToken);
    }

    public async Task<ProjectDto> CreateAsync(Guid workspaceId, CreateProjectRequest request, CancellationToken cancellationToken = default)
    {
        await _createValidator.EnsureValidAsync(request, cancellationToken);
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.CreateProjects, cancellationToken);
        var userId = _currentUser.RequireUserId();

        var key = request.Key.Trim().ToUpperInvariant();
        if (await _db.Projects.AnyAsync(p => p.WorkspaceId == workspaceId && p.Key == key, cancellationToken))
            throw new ConflictException("project_key_taken", $"The key '{key}' is already used by another project.");

        var project = new Project(workspaceId, request.Name, key, request.Description, request.Color?.ToUpperInvariant() ?? DefaultColor, request.Visibility, userId);
        _db.Projects.Add(project);
        _db.BoardColumns.AddRange(BoardColumn.Defaults(workspaceId, project.Id));
        _db.ProjectMembers.Add(new ProjectMember(workspaceId, project.Id, userId, ProjectRole.Manager));
        _db.Activities.Add(new ActivityEntry(workspaceId, project.Id, null, userId, ActivityType.ProjectCreated, _clock.GetUtcNow(),
            new Dictionary<string, string?> { ["name"] = project.Name }));

        await _db.SaveChangesAsync(cancellationToken);
        await _mediator.Publish(new ProjectAccessChangedEvent(workspaceId, project.Id), cancellationToken);

        return ToDto(project, ProjectRole.Manager, 0, 0);
    }

    public async Task<ProjectDto> UpdateAsync(Guid workspaceId, Guid projectId, UpdateProjectRequest request, CancellationToken cancellationToken = default)
    {
        await _updateValidator.EnsureValidAsync(request, cancellationToken);
        var access = await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Manage, cancellationToken);

        var project = await _db.Projects.FirstAsync(p => p.Id == projectId, cancellationToken);
        project.Update(request.Name, request.Description, request.Color.ToUpperInvariant(), request.Visibility);
        await _db.SaveChangesAsync(cancellationToken);

        return await LoadDtoAsync(projectId, access.Role, cancellationToken);
    }

    public async Task<ProjectDto> SetArchivedAsync(Guid workspaceId, Guid projectId, bool archived, CancellationToken cancellationToken = default)
    {
        var access = await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Manage, cancellationToken);

        var project = await _db.Projects.FirstAsync(p => p.Id == projectId, cancellationToken);
        if (project.IsArchived != archived)
        {
            if (archived)
                project.Archive();
            else
                project.Restore();

            await _db.SaveChangesAsync(cancellationToken);
            await _mediator.Publish(new ProjectAccessChangedEvent(workspaceId, projectId), cancellationToken);
        }

        return await LoadDtoAsync(projectId, access.Role, cancellationToken);
    }

    public async Task DeleteAsync(Guid workspaceId, Guid projectId, CancellationToken cancellationToken = default)
    {
        // Deleting throws away every task, so it takes workspace admin rights, not just project manager.
        await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Read, cancellationToken);
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.Manage, cancellationToken);

        var project = await _db.Projects.FirstAsync(p => p.Id == projectId, cancellationToken);
        _db.Projects.Remove(project);
        await _db.SaveChangesAsync(cancellationToken);

        await _mediator.Publish(new ProjectAccessChangedEvent(workspaceId, projectId), cancellationToken);
        await _mediator.Publish(new BoardChangedEvent(workspaceId, projectId), cancellationToken);
    }

    public async Task<ProjectAccessDto> GetAccessAsync(Guid workspaceId, Guid projectId, CancellationToken cancellationToken = default)
    {
        await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Read, cancellationToken);
        return await LoadAccessAsync(projectId, cancellationToken);
    }

    public async Task<ProjectAccessDto> SetMemberAsync(Guid workspaceId, Guid projectId, Guid userId, SetProjectMemberRequest request, CancellationToken cancellationToken = default)
    {
        await _memberValidator.EnsureValidAsync(request, cancellationToken);
        await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Manage, cancellationToken);

        if (await _access.GetWorkspaceRoleAsync(workspaceId, userId, cancellationToken) is null)
            throw new DomainException("not_a_member", "Only workspace members can be added to a project.");

        await _db.InTransactionAsync(async ct =>
        {
            // The manager count is checked under the project lock, so two parallel demotions cannot
            // both pass and leave the project without a manager.
            await _db.LockBoardAsync(projectId, ct);
            var member = await _db.ProjectMembers.FirstOrDefaultAsync(m => m.ProjectId == projectId && m.UserId == userId, ct);
            if (member is null)
            {
                _db.ProjectMembers.Add(new ProjectMember(workspaceId, projectId, userId, request.Role));
            }
            else
            {
                if (member.Role == ProjectRole.Manager && request.Role != ProjectRole.Manager)
                    await EnsureAnotherManagerAsync(projectId, ct);
                member.ChangeRole(request.Role);
            }

            await _db.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);

        await _mediator.Publish(new ProjectAccessChangedEvent(workspaceId, projectId), cancellationToken);
        return await LoadAccessAsync(projectId, cancellationToken);
    }

    public async Task<ProjectAccessDto> RemoveMemberAsync(Guid workspaceId, Guid projectId, Guid userId, CancellationToken cancellationToken = default)
    {
        await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Manage, cancellationToken);

        await _db.InTransactionAsync(async ct =>
        {
            await _db.LockBoardAsync(projectId, ct);
            var member = await _db.ProjectMembers.FirstOrDefaultAsync(m => m.ProjectId == projectId && m.UserId == userId, ct)
                ?? throw new NotFoundException("Project member", userId);

            if (member.Role == ProjectRole.Manager)
                await EnsureAnotherManagerAsync(projectId, ct);

            _db.ProjectMembers.Remove(member);
            await _db.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);

        await _mediator.Publish(new ProjectAccessChangedEvent(workspaceId, projectId), cancellationToken);
        return await LoadAccessAsync(projectId, cancellationToken);
    }

    public async Task<ProjectAccessDto> SetTeamAsync(Guid workspaceId, Guid projectId, Guid teamId, SetProjectMemberRequest request, CancellationToken cancellationToken = default)
    {
        await _memberValidator.EnsureValidAsync(request, cancellationToken);
        await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Manage, cancellationToken);

        if (!await _db.Teams.AnyAsync(t => t.Id == teamId && t.WorkspaceId == workspaceId, cancellationToken))
            throw new NotFoundException("Team", teamId);

        var grant = await _db.ProjectTeams.FirstOrDefaultAsync(t => t.ProjectId == projectId && t.TeamId == teamId, cancellationToken);
        if (grant is null)
            _db.ProjectTeams.Add(new ProjectTeam(workspaceId, projectId, teamId, request.Role));
        else
            grant.ChangeRole(request.Role);

        await _db.SaveChangesAsync(cancellationToken);
        await _mediator.Publish(new ProjectAccessChangedEvent(workspaceId, projectId), cancellationToken);
        return await LoadAccessAsync(projectId, cancellationToken);
    }

    public async Task<ProjectAccessDto> RemoveTeamAsync(Guid workspaceId, Guid projectId, Guid teamId, CancellationToken cancellationToken = default)
    {
        await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Manage, cancellationToken);

        var grant = await _db.ProjectTeams.FirstOrDefaultAsync(t => t.ProjectId == projectId && t.TeamId == teamId, cancellationToken)
            ?? throw new NotFoundException("Project team", teamId);

        _db.ProjectTeams.Remove(grant);
        await _db.SaveChangesAsync(cancellationToken);
        await _mediator.Publish(new ProjectAccessChangedEvent(workspaceId, projectId), cancellationToken);
        return await LoadAccessAsync(projectId, cancellationToken);
    }

    public async Task<IReadOnlyList<ColumnDto>> AddColumnAsync(Guid workspaceId, Guid projectId, SaveColumnRequest request, CancellationToken cancellationToken = default)
    {
        await _columnValidator.EnsureValidAsync(request, cancellationToken);
        await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Manage, cancellationToken);

        var columns = await LoadColumnsAsync(projectId, cancellationToken);
        if (columns.Count >= MaxColumns)
            throw new DomainException("column_limit", $"A board can have at most {MaxColumns} columns.");

        _db.BoardColumns.Add(new BoardColumn(workspaceId, projectId, request.Name, request.Category, columns.Count));
        return await SaveColumnsAsync(workspaceId, projectId, cancellationToken);
    }

    public async Task<IReadOnlyList<ColumnDto>> UpdateColumnAsync(Guid workspaceId, Guid projectId, Guid columnId, SaveColumnRequest request, CancellationToken cancellationToken = default)
    {
        await _columnValidator.EnsureValidAsync(request, cancellationToken);
        await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Manage, cancellationToken);

        var columns = await LoadColumnsAsync(projectId, cancellationToken);
        var column = columns.FirstOrDefault(c => c.Id == columnId) ?? throw new NotFoundException("Column", columnId);
        column.Update(request.Name, request.Category);
        return await SaveColumnsAsync(workspaceId, projectId, cancellationToken);
    }

    public async Task<IReadOnlyList<ColumnDto>> MoveColumnAsync(Guid workspaceId, Guid projectId, Guid columnId, MoveColumnRequest request, CancellationToken cancellationToken = default)
    {
        await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Manage, cancellationToken);

        var columns = await LoadColumnsAsync(projectId, cancellationToken);
        var column = columns.FirstOrDefault(c => c.Id == columnId) ?? throw new NotFoundException("Column", columnId);

        columns.Remove(column);
        columns.Insert(Math.Clamp(request.Index, 0, columns.Count), column);
        for (var i = 0; i < columns.Count; i++)
            columns[i].MoveTo(i);

        return await SaveColumnsAsync(workspaceId, projectId, cancellationToken);
    }

    public async Task<IReadOnlyList<ColumnDto>> DeleteColumnAsync(Guid workspaceId, Guid projectId, Guid columnId, CancellationToken cancellationToken = default)
    {
        await _access.DemandProjectAsync(workspaceId, projectId, ProjectPermissions.Manage, cancellationToken);

        var columns = await LoadColumnsAsync(projectId, cancellationToken);
        var column = columns.FirstOrDefault(c => c.Id == columnId) ?? throw new NotFoundException("Column", columnId);

        if (columns.Count == 1)
            throw new ConflictException("last_column", "A board needs at least one column.");
        if (await _db.Tasks.AnyAsync(t => t.ColumnId == columnId, cancellationToken))
            throw new ConflictException("column_not_empty", "Move or delete the tasks in this column first.");

        _db.BoardColumns.Remove(column);
        columns.Remove(column);
        for (var i = 0; i < columns.Count; i++)
            columns[i].MoveTo(i);

        return await SaveColumnsAsync(workspaceId, projectId, cancellationToken);
    }

    private Task<List<BoardColumn>> LoadColumnsAsync(Guid projectId, CancellationToken cancellationToken) =>
        _db.BoardColumns.Where(c => c.ProjectId == projectId).OrderBy(c => c.Position).ThenBy(c => c.Id).ToListAsync(cancellationToken);

    private async Task<IReadOnlyList<ColumnDto>> SaveColumnsAsync(Guid workspaceId, Guid projectId, CancellationToken cancellationToken)
    {
        await _db.SaveChangesAsync(cancellationToken);
        await _mediator.Publish(new BoardChangedEvent(workspaceId, projectId), cancellationToken);

        return await _db.BoardColumns.AsNoTracking()
            .Where(c => c.ProjectId == projectId)
            .OrderBy(c => c.Position).ThenBy(c => c.Id)
            .Select(c => new ColumnDto(c.Id, c.Name, c.Category, c.Position))
            .ToListAsync(cancellationToken);
    }

    private async Task<ProjectDto> LoadDtoAsync(Guid projectId, ProjectRole role, CancellationToken cancellationToken)
    {
        var row = await _db.Projects.AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => new
            {
                Project = p,
                Open = _db.Tasks.Count(t => t.ProjectId == p.Id && t.CompletedAt == null),
                Total = _db.Tasks.Count(t => t.ProjectId == p.Id)
            })
            .FirstAsync(cancellationToken);

        return ToDto(row.Project, role, row.Open, row.Total);
    }

    private async Task<ProjectAccessDto> LoadAccessAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var members = await _db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == projectId)
            .Join(_db.Users, m => m.UserId, u => u.Id, (m, u) => new { m.Role, User = u })
            .OrderByDescending(x => x.Role).ThenBy(x => x.User.DisplayName).ThenBy(x => x.User.Id)
            .ToListAsync(cancellationToken);

        var teams = await _db.ProjectTeams.AsNoTracking()
            .Where(t => t.ProjectId == projectId)
            .Join(_db.Teams, g => g.TeamId, t => t.Id, (g, t) => new { t.Id, t.Name, g.Role })
            .OrderBy(t => t.Name).ThenBy(t => t.Id)
            .Select(t => new ProjectTeamDto(t.Id, t.Name, t.Role))
            .ToListAsync(cancellationToken);

        return new ProjectAccessDto(members.Select(m => new ProjectMemberDto(m.User.ToSummary(), m.Role)).ToList(), teams);
    }

    private static ProjectDto ToDto(Project p, ProjectRole role, int open, int total) =>
        new(p.Id, p.WorkspaceId, p.Name, p.Key, p.Description, p.Color, p.Visibility, p.IsArchived, role, open, total, p.CreatedAt);

    private async Task EnsureAnotherManagerAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var managers = await _db.ProjectMembers.CountAsync(m => m.ProjectId == projectId && m.Role == ProjectRole.Manager, cancellationToken);
        if (managers <= 1)
            throw new ConflictException("last_manager", "A project must keep at least one manager.");
    }
}
