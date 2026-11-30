using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Exceptions;

namespace TaskFlow.Domain.Security;

/// <summary>
/// Rules for changing who belongs to a workspace and with which role.
/// </summary>
public static class MembershipRules
{
    /// <summary>
    /// Validates that <paramref name="actor"/> may move a member from <paramref name="current"/> to
    /// <paramref name="requested"/>. <paramref name="ownerCount"/> is the number of owners before the change.
    /// </summary>
    public static void EnsureCanChangeRole(WorkspaceRole actor, WorkspaceRole current, WorkspaceRole requested, int ownerCount, bool isSelf)
    {
        if (actor < WorkspaceRole.Admin)
            throw new ForbiddenException();

        // Only owners hand out or take away ownership; admins cannot touch owners.
        if ((requested == WorkspaceRole.Owner || current == WorkspaceRole.Owner) && actor != WorkspaceRole.Owner)
            throw new ForbiddenException("Only an owner can change ownership.");

        // Admins cannot promote someone above themselves or edit other admins.
        if (actor == WorkspaceRole.Admin && current == WorkspaceRole.Admin && !isSelf)
            throw new ForbiddenException("Admins cannot change the role of other admins.");

        if (current == WorkspaceRole.Owner && requested != WorkspaceRole.Owner && ownerCount <= 1)
            throw new ConflictException("last_owner", "A workspace must keep at least one owner.");
    }

    public static void EnsureCanRemove(WorkspaceRole actor, WorkspaceRole target, int ownerCount, bool isSelf)
    {
        if (target == WorkspaceRole.Owner && ownerCount <= 1)
            throw new ConflictException("last_owner", "A workspace must keep at least one owner.");

        // Anyone may leave; removing others needs admin rights and cannot reach above the actor.
        if (isSelf)
            return;

        if (actor < WorkspaceRole.Admin || target > actor || (target == actor && actor == WorkspaceRole.Admin))
            throw new ForbiddenException();
    }

    public static void EnsureCanInvite(WorkspaceRole actor, WorkspaceRole invitedRole)
    {
        if (actor < WorkspaceRole.Admin)
            throw new ForbiddenException();

        if (invitedRole == WorkspaceRole.Owner && actor != WorkspaceRole.Owner)
            throw new ForbiddenException("Only an owner can invite another owner.");
    }
}
