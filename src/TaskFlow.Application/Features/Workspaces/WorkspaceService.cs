using System.Globalization;
using System.Text;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Common;
using TaskFlow.Application.Features.Auth;
using TaskFlow.Application.Features.Notifications;
using TaskFlow.Application.Security;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Exceptions;
using TaskFlow.Domain.Security;

namespace TaskFlow.Application.Features.Workspaces;

public interface IWorkspaceService
{
    Task<WorkspaceDto> CreateAsync(CreateWorkspaceRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WorkspaceDto>> ListMineAsync(CancellationToken cancellationToken = default);

    Task<WorkspaceDto> GetAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<WorkspaceDto> UpdateAsync(Guid workspaceId, UpdateWorkspaceRequest request, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MemberDto>> ListMembersAsync(Guid workspaceId, string? search, CancellationToken cancellationToken = default);

    Task<MemberDto> ChangeRoleAsync(Guid workspaceId, Guid userId, ChangeMemberRoleRequest request, CancellationToken cancellationToken = default);

    Task RemoveMemberAsync(Guid workspaceId, Guid userId, CancellationToken cancellationToken = default);

    Task<InvitationDto> InviteAsync(Guid workspaceId, CreateInvitationRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InvitationDto>> ListInvitationsAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task RevokeInvitationAsync(Guid workspaceId, Guid invitationId, CancellationToken cancellationToken = default);

    Task<WorkspaceDto> AcceptInvitationAsync(AcceptInvitationRequest request, CancellationToken cancellationToken = default);
}

internal sealed class WorkspaceService : IWorkspaceService
{
    private readonly IAppDbContext _db;
    private readonly IAccessControl _access;
    private readonly ICurrentUser _currentUser;
    private readonly ITokenService _tokens;
    private readonly INotificationSender _notifications;
    private readonly IEmailSender _email;
    private readonly TimeProvider _clock;
    private readonly SecurityOptions _security;
    private readonly IValidator<CreateWorkspaceRequest> _createValidator;
    private readonly IValidator<UpdateWorkspaceRequest> _updateValidator;
    private readonly IValidator<ChangeMemberRoleRequest> _roleValidator;
    private readonly IValidator<CreateInvitationRequest> _inviteValidator;
    private readonly IValidator<AcceptInvitationRequest> _acceptValidator;

    public WorkspaceService(
        IAppDbContext db,
        IAccessControl access,
        ICurrentUser currentUser,
        ITokenService tokens,
        INotificationSender notifications,
        IEmailSender email,
        TimeProvider clock,
        IOptions<SecurityOptions> security,
        IValidator<CreateWorkspaceRequest> createValidator,
        IValidator<UpdateWorkspaceRequest> updateValidator,
        IValidator<ChangeMemberRoleRequest> roleValidator,
        IValidator<CreateInvitationRequest> inviteValidator,
        IValidator<AcceptInvitationRequest> acceptValidator)
    {
        _db = db;
        _access = access;
        _currentUser = currentUser;
        _tokens = tokens;
        _notifications = notifications;
        _email = email;
        _clock = clock;
        _security = security.Value;
        _createValidator = createValidator;
        _updateValidator = updateValidator;
        _roleValidator = roleValidator;
        _inviteValidator = inviteValidator;
        _acceptValidator = acceptValidator;
    }

    public async Task<WorkspaceDto> CreateAsync(CreateWorkspaceRequest request, CancellationToken cancellationToken = default)
    {
        await _createValidator.EnsureValidAsync(request, cancellationToken);
        var userId = _currentUser.RequireUserId();

        var workspace = new Workspace(request.Name, Slugify(request.Name), userId);
        workspace.Update(request.Name, request.Description);
        _db.Workspaces.Add(workspace);
        _db.WorkspaceMembers.Add(new WorkspaceMember(workspace.Id, userId, WorkspaceRole.Owner, _clock.GetUtcNow()));
        await _db.SaveChangesAsync(cancellationToken);

        return ToDto(workspace, WorkspaceRole.Owner);
    }

    public async Task<IReadOnlyList<WorkspaceDto>> ListMineAsync(CancellationToken cancellationToken = default)
    {
        var userId = _currentUser.RequireUserId();

        var rows = await _db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.UserId == userId)
            .Join(_db.Workspaces, m => m.WorkspaceId, w => w.Id, (m, w) => new { Workspace = w, m.Role })
            .OrderBy(x => x.Workspace.Name).ThenBy(x => x.Workspace.Id)
            .ToListAsync(cancellationToken);

        return rows.Select(x => ToDto(x.Workspace, x.Role)).ToList();
    }

    public async Task<WorkspaceDto> GetAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var role = await _access.DemandMemberAsync(workspaceId, cancellationToken);
        var workspace = await _db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, cancellationToken)
            ?? throw new NotFoundException("Workspace", workspaceId);
        return ToDto(workspace, role);
    }

    public async Task<WorkspaceDto> UpdateAsync(Guid workspaceId, UpdateWorkspaceRequest request, CancellationToken cancellationToken = default)
    {
        await _updateValidator.EnsureValidAsync(request, cancellationToken);
        var role = await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.Manage, cancellationToken);

        var workspace = await _db.Workspaces.FirstAsync(w => w.Id == workspaceId, cancellationToken);
        workspace.Update(request.Name, request.Description);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(workspace, role);
    }

    public async Task DeleteAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.Delete, cancellationToken);

        var workspace = await _db.Workspaces.FirstAsync(w => w.Id == workspaceId, cancellationToken);
        var members = await _db.WorkspaceMembers.Where(m => m.WorkspaceId == workspaceId).ToListAsync(cancellationToken);
        foreach (var member in members)
            member.MarkRemoved();

        // Child rows go with the workspace through ON DELETE CASCADE.
        _db.Workspaces.Remove(workspace);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<MemberDto>> ListMembersAsync(Guid workspaceId, string? search, CancellationToken cancellationToken = default)
    {
        await _access.DemandMemberAsync(workspaceId, cancellationToken);

        var query = _db.WorkspaceMembers.AsNoTracking().Include(m => m.User).Where(m => m.WorkspaceId == workspaceId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(m => m.User!.DisplayName.ToLower().Contains(term) || m.User!.Email.Contains(term));
        }

        var members = await query.OrderByDescending(m => m.Role).ThenBy(m => m.User!.DisplayName).ThenBy(m => m.UserId).ToListAsync(cancellationToken);
        return members.Select(ToDto).ToList();
    }

    public async Task<MemberDto> ChangeRoleAsync(Guid workspaceId, Guid userId, ChangeMemberRoleRequest request, CancellationToken cancellationToken = default)
    {
        await _roleValidator.EnsureValidAsync(request, cancellationToken);
        await _access.DemandMemberAsync(workspaceId, cancellationToken);
        var actorId = _currentUser.RequireUserId();

        var (member, changed) = await _db.InTransactionAsync(async ct =>
        {
            // Rules about owners are checked against the committed state: two owners stepping down at
            // the same time must not leave the workspace without one.
            await _db.LockWorkspaceAsync(workspaceId, ct);
            var actorRole = await CurrentRoleAsync(workspaceId, actorId, ct);

            var member = await _db.WorkspaceMembers.Include(m => m.User)
                .FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId, ct)
                ?? throw new NotFoundException("Member", userId);

            var owners = await _db.WorkspaceMembers.CountAsync(m => m.WorkspaceId == workspaceId && m.Role == WorkspaceRole.Owner, ct);
            MembershipRules.EnsureCanChangeRole(actorRole, member.Role, request.Role, owners, actorId == userId);

            if (member.Role == request.Role)
                return (member, false);

            member.ChangeRole(request.Role);
            await _db.SaveChangesAsync(ct);
            return (member, true);
        }, cancellationToken);

        if (changed && userId != actorId)
        {
            var workspaceName = await _db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.Name).FirstAsync(cancellationToken);
            await _notifications.SendAsync(
                [new Notification(userId, workspaceId, NotificationType.RoleChanged, $"Your role in {workspaceName} is now {request.Role}", null, _clock.GetUtcNow())],
                cancellationToken);
        }

        return ToDto(member);
    }

    public async Task RemoveMemberAsync(Guid workspaceId, Guid userId, CancellationToken cancellationToken = default)
    {
        await _access.DemandMemberAsync(workspaceId, cancellationToken);
        var actorId = _currentUser.RequireUserId();

        await _db.InTransactionAsync(async ct =>
        {
            await _db.LockWorkspaceAsync(workspaceId, ct);
            var actorRole = await CurrentRoleAsync(workspaceId, actorId, ct);

            var member = await _db.WorkspaceMembers.FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId, ct)
                ?? throw new NotFoundException("Member", userId);

            var owners = await _db.WorkspaceMembers.CountAsync(m => m.WorkspaceId == workspaceId && m.Role == WorkspaceRole.Owner, ct);
            MembershipRules.EnsureCanRemove(actorRole, member.Role, owners, actorId == userId);

            // Grants that only made sense while the user was a member go with the membership.
            await _db.ProjectMembers.Where(m => m.WorkspaceId == workspaceId && m.UserId == userId).ExecuteDeleteAsync(ct);
            await _db.TeamMembers.Where(m => m.WorkspaceId == workspaceId && m.UserId == userId).ExecuteDeleteAsync(ct);

            // So do their inbox entries for the workspace (titles and comment excerpts they may no
            // longer read) and their open assignments.
            await _db.Notifications.Where(n => n.UserId == userId && n.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
            var assigned = await _db.Tasks.Where(t => t.WorkspaceId == workspaceId && t.AssigneeId == userId && t.CompletedAt == null).ToListAsync(ct);
            foreach (var task in assigned)
                task.AssignTo(null, actorId);

            member.MarkRemoved();
            _db.WorkspaceMembers.Remove(member);
            await _db.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// The actor's role read under the workspace lock, not from the access cache, so a role that was
    /// just taken away cannot be used once more.
    /// </summary>
    private async Task<WorkspaceRole> CurrentRoleAsync(Guid workspaceId, Guid userId, CancellationToken cancellationToken) =>
        await _db.WorkspaceMembers.Where(m => m.WorkspaceId == workspaceId && m.UserId == userId)
            .Select(m => (WorkspaceRole?)m.Role).FirstOrDefaultAsync(cancellationToken)
        ?? throw new ForbiddenException();

    public async Task<InvitationDto> InviteAsync(Guid workspaceId, CreateInvitationRequest request, CancellationToken cancellationToken = default)
    {
        await _inviteValidator.EnsureValidAsync(request, cancellationToken);
        var actorRole = await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.ManageMembers, cancellationToken);
        MembershipRules.EnsureCanInvite(actorRole, request.Role);

        var email = User.NormalizeEmail(request.Email);
        var now = _clock.GetUtcNow();

        var alreadyMember = await _db.WorkspaceMembers.AnyAsync(m => m.WorkspaceId == workspaceId && m.User!.Email == email, cancellationToken);
        if (alreadyMember)
            throw new ConflictException("already_member", "This person is already a member of the workspace.");

        // A new invitation replaces any pending one for the same address.
        var pending = await _db.WorkspaceInvitations
            .Where(i => i.WorkspaceId == workspaceId && i.Email == email && i.AcceptedAt == null && i.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var old in pending)
            old.Revoke(now);

        var token = _tokens.CreateRefreshToken();
        var invitation = new WorkspaceInvitation(workspaceId, email, request.Role, _tokens.Hash(token), _currentUser.RequireUserId(), now, now.AddDays(_security.InvitationDays));
        _db.WorkspaceInvitations.Add(invitation);
        await _db.SaveChangesAsync(cancellationToken);

        var workspaceName = await _db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.Name).FirstAsync(cancellationToken);
        await _email.SendAsync(email, $"You are invited to {workspaceName}",
            $"Accept the invitation with this token: {token}. It expires on {invitation.ExpiresAt:yyyy-MM-dd}.", cancellationToken);

        var invitedUserId = await _db.Users.Where(u => u.Email == email).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(cancellationToken);
        if (invitedUserId is { } invitedId)
        {
            await _notifications.SendAsync(
                [new Notification(invitedId, workspaceId, NotificationType.InvitationReceived, $"You were invited to {workspaceName}", $"Role: {request.Role}", now)],
                cancellationToken);
        }

        return ToDto(invitation, now) with { Token = token };
    }

    public async Task<IReadOnlyList<InvitationDto>> ListInvitationsAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.ManageMembers, cancellationToken);
        var now = _clock.GetUtcNow();

        var invitations = await _db.WorkspaceInvitations.AsNoTracking()
            .Where(i => i.WorkspaceId == workspaceId)
            .OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.Id)
            .Take(200)
            .ToListAsync(cancellationToken);

        return invitations.Select(i => ToDto(i, now)).ToList();
    }

    public async Task RevokeInvitationAsync(Guid workspaceId, Guid invitationId, CancellationToken cancellationToken = default)
    {
        await _access.DemandWorkspaceAsync(workspaceId, WorkspacePermissions.ManageMembers, cancellationToken);

        var invitation = await _db.WorkspaceInvitations.FirstOrDefaultAsync(i => i.Id == invitationId && i.WorkspaceId == workspaceId, cancellationToken)
            ?? throw new NotFoundException("Invitation", invitationId);

        invitation.Revoke(_clock.GetUtcNow());
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<WorkspaceDto> AcceptInvitationAsync(AcceptInvitationRequest request, CancellationToken cancellationToken = default)
    {
        await _acceptValidator.EnsureValidAsync(request, cancellationToken);
        var userId = _currentUser.RequireUserId();
        var now = _clock.GetUtcNow();
        var hash = _tokens.Hash(request.Token);

        var invitation = await _db.WorkspaceInvitations.FirstOrDefaultAsync(i => i.TokenHash == hash, cancellationToken);
        if (invitation is null || !invitation.IsPending(now))
            throw new DomainException("invitation_invalid", "The invitation is invalid, expired or already used.");

        var user = await _db.Users.FirstAsync(u => u.Id == userId, cancellationToken);
        if (user.Email != invitation.Email)
            throw new ForbiddenException("This invitation was sent to a different email address.");

        var member = await _db.WorkspaceMembers.FirstOrDefaultAsync(m => m.WorkspaceId == invitation.WorkspaceId && m.UserId == userId, cancellationToken);
        if (member is null)
        {
            member = new WorkspaceMember(invitation.WorkspaceId, userId, invitation.Role, now);
            _db.WorkspaceMembers.Add(member);
        }

        invitation.Accept(userId, now);
        await _db.SaveChangesAsync(cancellationToken);

        var workspace = await _db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == invitation.WorkspaceId, cancellationToken);
        return ToDto(workspace, member.Role);
    }

    internal static string Slugify(string name)
    {
        var builder = new StringBuilder();
        foreach (var c in name.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
                builder.Append(c);
            else if (builder.Length > 0 && builder[^1] != '-')
                builder.Append('-');
        }

        var slug = builder.ToString().Trim('-');
        if (slug.Length > 40)
            slug = slug[..40].TrimEnd('-');
        if (slug.Length == 0)
            slug = "workspace";

        return string.Create(CultureInfo.InvariantCulture, $"{slug}-{Guid.NewGuid().ToString("N")[..6]}");
    }

    private static WorkspaceDto ToDto(Workspace workspace, WorkspaceRole role) =>
        new(workspace.Id, workspace.Name, workspace.Slug, workspace.Description, role, RolePermissions.For(role), workspace.CreatedAt);

    private static MemberDto ToDto(WorkspaceMember member) =>
        new(member.User!.ToSummary(), member.User!.Email, member.Role, member.JoinedAt);

    private static InvitationDto ToDto(WorkspaceInvitation invitation, DateTimeOffset now)
    {
        var status = invitation.AcceptedAt is not null ? "Accepted"
            : invitation.RevokedAt is not null ? "Revoked"
            : invitation.ExpiresAt <= now ? "Expired"
            : "Pending";
        return new InvitationDto(invitation.Id, invitation.Email, invitation.Role, invitation.ExpiresAt, status);
    }
}
