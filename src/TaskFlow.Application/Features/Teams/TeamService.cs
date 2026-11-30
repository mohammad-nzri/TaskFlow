using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Common;
using TaskFlow.Application.Features.Auth;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Exceptions;
using TaskFlow.Domain.Security;

namespace TaskFlow.Application.Features.Teams;

public sealed record SaveTeamRequest(string Name, string? Description);

public sealed record TeamDto(Guid Id, string Name, string? Description, IReadOnlyList<UserSummaryDto> Members);

public sealed class SaveTeamRequestValidator : AbstractValidator<SaveTeamRequest>
{
    public SaveTeamRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(80);
        RuleFor(x => x.Description).MaximumLength(500);
    }
}

public interface ITeamService
{
    Task<IReadOnlyList<TeamDto>> ListAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<TeamDto> GetAsync(Guid workspaceId, Guid teamId, CancellationToken cancellationToken = default);

    Task<TeamDto> CreateAsync(Guid workspaceId, SaveTeamRequest request, CancellationToken cancellationToken = default);

    Task<TeamDto> UpdateAsync(Guid workspaceId, Guid teamId, SaveTeamRequest request, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid workspaceId, Guid teamId, CancellationToken cancellationToken = default);

    Task<TeamDto> AddMemberAsync(Guid workspaceId, Guid teamId, Guid userId, CancellationToken cancellationToken = default);

    Task<TeamDto> RemoveMemberAsync(Guid workspaceId, Guid teamId, Guid userId, CancellationToken cancellationToken = default);
}

internal sealed class TeamService : ITeamService
{
    private readonly IAppDbContext _db;
    private readonly IAccessControl _access;
    private readonly IValidator<SaveTeamRequest> _validator;

    public TeamService(IAppDbContext db, IAccessControl access, IValidator<SaveTeamRequest> validator)
    {
        _db = db;
        _access = access;
        _validator = validator;
    }

    public async Task<IReadOnlyList<TeamDto>> ListAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        await _access.DemandMemberAsync(workspaceId, cancellationToken);

        var teams = await _db.Teams.AsNoTracking().Include(t => t.Members)
            .Where(t => t.WorkspaceId == workspaceId)
            .OrderBy(t => t.Name).ThenBy(t => t.Id)
            .ToListAsync(cancellationToken);

        var users = await LoadUsersAsync(teams.SelectMany(t => t.Members).Select(m => m.UserId), cancellationToken);
        return teams.Select(t => ToDto(t, users)).ToList();
    }

    public async Task<TeamDto> GetAsync(Guid workspaceId, Guid teamId, CancellationToken cancellationToken = default)
    {
        await _access.DemandMemberAsync(workspaceId, cancellationToken);
        var team = await FindAsync(workspaceId, teamId, tracking: false, cancellationToken);
        return await ToDtoAsync(team, cancellationToken);
    }

    public async Task<TeamDto> CreateAsync(Guid workspaceId, SaveTeamRequest request, CancellationToken cancellationToken = default)
    {
        await _validator.EnsureValidAsync(request, cancellationToken);
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.ManageTeams, cancellationToken);
        await EnsureUniqueNameAsync(workspaceId, request.Name, null, cancellationToken);

        var team = new Team(workspaceId, request.Name, request.Description);
        _db.Teams.Add(team);
        await _db.SaveChangesAsync(cancellationToken);
        return await ToDtoAsync(team, cancellationToken);
    }

    public async Task<TeamDto> UpdateAsync(Guid workspaceId, Guid teamId, SaveTeamRequest request, CancellationToken cancellationToken = default)
    {
        await _validator.EnsureValidAsync(request, cancellationToken);
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.ManageTeams, cancellationToken);
        await EnsureUniqueNameAsync(workspaceId, request.Name, teamId, cancellationToken);

        var team = await FindAsync(workspaceId, teamId, tracking: true, cancellationToken);
        team.Update(request.Name, request.Description);
        await _db.SaveChangesAsync(cancellationToken);
        return await ToDtoAsync(team, cancellationToken);
    }

    public async Task DeleteAsync(Guid workspaceId, Guid teamId, CancellationToken cancellationToken = default)
    {
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.ManageTeams, cancellationToken);
        var team = await FindAsync(workspaceId, teamId, tracking: true, cancellationToken);

        foreach (var member in team.Members.ToList())
            team.RemoveMember(member.UserId);

        _db.Teams.Remove(team);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<TeamDto> AddMemberAsync(Guid workspaceId, Guid teamId, Guid userId, CancellationToken cancellationToken = default)
    {
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.ManageTeams, cancellationToken);

        if (await _access.GetWorkspaceRoleAsync(workspaceId, userId, cancellationToken) is null)
            throw new DomainException("not_a_member", "Only workspace members can join a team.");

        var team = await FindAsync(workspaceId, teamId, tracking: true, cancellationToken);
        if (team.AddMember(userId))
            await _db.SaveChangesAsync(cancellationToken);

        return await ToDtoAsync(team, cancellationToken);
    }

    public async Task<TeamDto> RemoveMemberAsync(Guid workspaceId, Guid teamId, Guid userId, CancellationToken cancellationToken = default)
    {
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.ManageTeams, cancellationToken);

        var team = await FindAsync(workspaceId, teamId, tracking: true, cancellationToken);
        if (team.RemoveMember(userId))
            await _db.SaveChangesAsync(cancellationToken);

        return await ToDtoAsync(team, cancellationToken);
    }

    private async Task<Team> FindAsync(Guid workspaceId, Guid teamId, bool tracking, CancellationToken cancellationToken)
    {
        var query = _db.Teams.Include(t => t.Members).Where(t => t.Id == teamId && t.WorkspaceId == workspaceId);
        if (!tracking)
            query = query.AsNoTracking();
        return await query.FirstOrDefaultAsync(cancellationToken) ?? throw new NotFoundException("Team", teamId);
    }

    private async Task EnsureUniqueNameAsync(Guid workspaceId, string name, Guid? exceptId, CancellationToken cancellationToken)
    {
        var normalized = name.Trim().ToLower();
        var exists = await _db.Teams.AnyAsync(t => t.WorkspaceId == workspaceId && t.Name.ToLower() == normalized && t.Id != exceptId, cancellationToken);
        if (exists)
            throw new ConflictException("team_name_taken", "A team with this name already exists.");
    }

    private async Task<TeamDto> ToDtoAsync(Team team, CancellationToken cancellationToken) =>
        ToDto(team, await LoadUsersAsync(team.Members.Select(m => m.UserId), cancellationToken));

    private async Task<Dictionary<Guid, User>> LoadUsersAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var distinct = ids.Distinct().ToList();
        return await _db.Users.AsNoTracking().Where(u => distinct.Contains(u.Id)).ToDictionaryAsync(u => u.Id, cancellationToken);
    }

    private static TeamDto ToDto(Team team, IReadOnlyDictionary<Guid, User> users) =>
        new(team.Id, team.Name, team.Description,
            team.Members.Where(m => users.ContainsKey(m.UserId)).Select(m => users[m.UserId].ToSummary()).OrderBy(u => u.DisplayName).ToList());
}
