using TaskFlow.Domain.Common;
using TaskFlow.Domain.Events;

namespace TaskFlow.Domain.Entities;

/// <summary>
/// A named group of workspace members. Projects can grant a role to a whole team at once.
/// </summary>
public sealed class Team : BaseEntity, IWorkspaceScoped, IHasTimestamps, IAuditable
{
    private readonly List<TeamMember> _members = [];

    private Team()
    {
    }

    public Team(Guid workspaceId, string name, string? description)
    {
        WorkspaceId = workspaceId;
        Name = name.Trim();
        Description = Normalize(description);
    }

    public Guid WorkspaceId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public IReadOnlyCollection<TeamMember> Members => _members;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public void Update(string name, string? description)
    {
        Name = name.Trim();
        Description = Normalize(description);
    }

    public bool AddMember(Guid userId)
    {
        if (_members.Any(m => m.UserId == userId))
            return false;

        _members.Add(new TeamMember(Id, WorkspaceId, userId));
        Raise(new TeamMembershipChangedEvent(WorkspaceId, Id));
        return true;
    }

    public bool RemoveMember(Guid userId)
    {
        var member = _members.FirstOrDefault(m => m.UserId == userId);
        if (member is null)
            return false;

        _members.Remove(member);
        Raise(new TeamMembershipChangedEvent(WorkspaceId, Id));
        return true;
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed class TeamMember : BaseEntity, IWorkspaceScoped
{
    private TeamMember()
    {
    }

    public TeamMember(Guid teamId, Guid workspaceId, Guid userId)
    {
        TeamId = teamId;
        WorkspaceId = workspaceId;
        UserId = userId;
    }

    public Guid TeamId { get; private set; }

    public Guid WorkspaceId { get; private set; }

    public Guid UserId { get; private set; }
}
