using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Security;

namespace TaskFlow.UnitTests.Domain;

public class RolePermissionsTests
{
    [Fact]
    public void Viewer_can_only_read()
    {
        RolePermissions.For(WorkspaceRole.Viewer).Should().BeEquivalentTo(WorkspacePermissions.Read);
    }

    [Fact]
    public void Member_can_create_projects_but_not_manage_the_workspace()
    {
        RolePermissions.Grants(WorkspaceRole.Member, WorkspacePermissions.CreateProjects).Should().BeTrue();
        RolePermissions.Grants(WorkspaceRole.Member, WorkspacePermissions.Manage).Should().BeFalse();
        RolePermissions.Grants(WorkspaceRole.Member, WorkspacePermissions.ManageMembers).Should().BeFalse();
        RolePermissions.Grants(WorkspaceRole.Member, WorkspacePermissions.ReadAudit).Should().BeFalse();
    }

    [Fact]
    public void Admin_has_everything_except_deleting_the_workspace()
    {
        WorkspacePermissions.All.Except([WorkspacePermissions.Delete])
            .Should().OnlyContain(p => RolePermissions.Grants(WorkspaceRole.Admin, p));
        RolePermissions.Grants(WorkspaceRole.Admin, WorkspacePermissions.Delete).Should().BeFalse();
    }

    [Fact]
    public void Owner_has_every_permission()
    {
        WorkspacePermissions.All.Should().OnlyContain(p => RolePermissions.Grants(WorkspaceRole.Owner, p));
    }

    [Theory]
    [InlineData(ProjectRole.Viewer, ProjectPermissions.Read, true)]
    [InlineData(ProjectRole.Viewer, ProjectPermissions.EditTasks, false)]
    [InlineData(ProjectRole.Viewer, ProjectPermissions.Comment, false)]
    [InlineData(ProjectRole.Editor, ProjectPermissions.EditTasks, true)]
    [InlineData(ProjectRole.Editor, ProjectPermissions.Comment, true)]
    [InlineData(ProjectRole.Editor, ProjectPermissions.Manage, false)]
    [InlineData(ProjectRole.Manager, ProjectPermissions.Manage, true)]
    public void Project_roles_grant_the_expected_permissions(ProjectRole role, string permission, bool expected)
    {
        RolePermissions.Grants(role, permission).Should().Be(expected);
    }
}
