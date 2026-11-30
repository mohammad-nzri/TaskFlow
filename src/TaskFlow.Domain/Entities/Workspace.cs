using TaskFlow.Domain.Common;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Events;

namespace TaskFlow.Domain.Entities;

/// <summary>
/// The tenant boundary. Every project, task, label and team belongs to exactly one workspace and is
/// only reachable through it.
/// </summary>
public sealed class Workspace : BaseEntity, IHasTimestamps, IAuditable
{
    private Workspace()
    {
    }

    public Workspace(string name, string slug, Guid createdById)
    {
        Name = name.Trim();
        Slug = slug;
        CreatedById = createdById;
    }

    public string Name { get; private set; } = string.Empty;

    public string Slug { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public Guid CreatedById { get; private set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public void Update(string name, string? description)
    {
        Name = name.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
    }
}

public sealed class WorkspaceMember : BaseEntity, IWorkspaceScoped, IAuditable
{
    private WorkspaceMember()
    {
    }

    public WorkspaceMember(Guid workspaceId, Guid userId, WorkspaceRole role, DateTimeOffset joinedAt)
    {
        WorkspaceId = workspaceId;
        UserId = userId;
        Role = role;
        JoinedAt = joinedAt;
        Raise(new MembershipChangedEvent(workspaceId, userId, role));
    }

    public Guid WorkspaceId { get; private set; }

    public Guid UserId { get; private set; }

    public User? User { get; private set; }

    public WorkspaceRole Role { get; private set; }

    public DateTimeOffset JoinedAt { get; private set; }

    public void ChangeRole(WorkspaceRole role)
    {
        if (Role == role)
            return;

        Role = role;
        Raise(new MembershipChangedEvent(WorkspaceId, UserId, role));
    }

    public void MarkRemoved() => Raise(new MembershipChangedEvent(WorkspaceId, UserId, null));
}

public sealed class WorkspaceInvitation : BaseEntity, IWorkspaceScoped, IAuditable
{
    private WorkspaceInvitation()
    {
    }

    public WorkspaceInvitation(Guid workspaceId, string email, WorkspaceRole role, string tokenHash, Guid invitedById, DateTimeOffset createdAt, DateTimeOffset expiresAt)
    {
        WorkspaceId = workspaceId;
        Email = User.NormalizeEmail(email);
        Role = role;
        TokenHash = tokenHash;
        InvitedById = invitedById;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
    }

    public Guid WorkspaceId { get; private set; }

    public string Email { get; private set; } = string.Empty;

    public WorkspaceRole Role { get; private set; }

    public string TokenHash { get; private set; } = string.Empty;

    public Guid InvitedById { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? AcceptedAt { get; private set; }

    public Guid? AcceptedById { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public bool IsPending(DateTimeOffset now) => AcceptedAt is null && RevokedAt is null && ExpiresAt > now;

    public void Accept(Guid userId, DateTimeOffset now)
    {
        AcceptedAt = now;
        AcceptedById = userId;
    }

    public void Revoke(DateTimeOffset now) => RevokedAt = now;
}
