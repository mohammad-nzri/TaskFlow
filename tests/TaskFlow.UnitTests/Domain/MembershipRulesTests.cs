using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Exceptions;
using TaskFlow.Domain.Security;

namespace TaskFlow.UnitTests.Domain;

public class MembershipRulesTests
{
    [Fact]
    public void Members_cannot_change_roles()
    {
        var act = () => MembershipRules.EnsureCanChangeRole(WorkspaceRole.Member, WorkspaceRole.Viewer, WorkspaceRole.Member, 1, false);
        act.Should().Throw<ForbiddenException>();
    }

    [Fact]
    public void Admins_cannot_grant_or_remove_ownership()
    {
        var promote = () => MembershipRules.EnsureCanChangeRole(WorkspaceRole.Admin, WorkspaceRole.Member, WorkspaceRole.Owner, 1, false);
        var demote = () => MembershipRules.EnsureCanChangeRole(WorkspaceRole.Admin, WorkspaceRole.Owner, WorkspaceRole.Member, 2, false);

        promote.Should().Throw<ForbiddenException>();
        demote.Should().Throw<ForbiddenException>();
    }

    [Fact]
    public void Admins_cannot_change_other_admins()
    {
        var act = () => MembershipRules.EnsureCanChangeRole(WorkspaceRole.Admin, WorkspaceRole.Admin, WorkspaceRole.Viewer, 1, false);
        act.Should().Throw<ForbiddenException>();
    }

    [Fact]
    public void Admins_can_change_members_and_viewers()
    {
        var act = () => MembershipRules.EnsureCanChangeRole(WorkspaceRole.Admin, WorkspaceRole.Viewer, WorkspaceRole.Admin, 1, false);
        act.Should().NotThrow();
    }

    [Fact]
    public void The_last_owner_cannot_be_demoted()
    {
        var act = () => MembershipRules.EnsureCanChangeRole(WorkspaceRole.Owner, WorkspaceRole.Owner, WorkspaceRole.Admin, 1, true);
        act.Should().Throw<ConflictException>().Which.Code.Should().Be("last_owner");
    }

    [Fact]
    public void An_owner_can_step_down_when_another_owner_remains()
    {
        var act = () => MembershipRules.EnsureCanChangeRole(WorkspaceRole.Owner, WorkspaceRole.Owner, WorkspaceRole.Admin, 2, true);
        act.Should().NotThrow();
    }

    [Fact]
    public void Anyone_can_leave_except_the_last_owner()
    {
        var viewerLeaves = () => MembershipRules.EnsureCanRemove(WorkspaceRole.Viewer, WorkspaceRole.Viewer, 1, true);
        var lastOwnerLeaves = () => MembershipRules.EnsureCanRemove(WorkspaceRole.Owner, WorkspaceRole.Owner, 1, true);

        viewerLeaves.Should().NotThrow();
        lastOwnerLeaves.Should().Throw<ConflictException>();
    }

    [Theory]
    [InlineData(WorkspaceRole.Member, WorkspaceRole.Viewer)]
    [InlineData(WorkspaceRole.Admin, WorkspaceRole.Owner)]
    [InlineData(WorkspaceRole.Admin, WorkspaceRole.Admin)]
    public void Removing_others_needs_a_higher_role(WorkspaceRole actor, WorkspaceRole target)
    {
        var act = () => MembershipRules.EnsureCanRemove(actor, target, 2, false);
        act.Should().Throw<ForbiddenException>();
    }

    [Fact]
    public void Only_owners_invite_owners()
    {
        var admin = () => MembershipRules.EnsureCanInvite(WorkspaceRole.Admin, WorkspaceRole.Owner);
        var owner = () => MembershipRules.EnsureCanInvite(WorkspaceRole.Owner, WorkspaceRole.Owner);
        var member = () => MembershipRules.EnsureCanInvite(WorkspaceRole.Member, WorkspaceRole.Viewer);

        admin.Should().Throw<ForbiddenException>();
        owner.Should().NotThrow();
        member.Should().Throw<ForbiddenException>();
    }
}
