using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Security;

namespace TaskFlow.UnitTests.Domain;

public class ProjectAccessEvaluatorTests
{
    [Theory]
    [InlineData(WorkspaceRole.Admin)]
    [InlineData(WorkspaceRole.Owner)]
    public void Workspace_admins_manage_every_project_including_private_ones(WorkspaceRole role)
    {
        ProjectAccessEvaluator.Evaluate(role, ProjectVisibility.Private, null, []).Should().Be(ProjectRole.Manager);
    }

    [Fact]
    public void Members_edit_workspace_visible_projects_by_default()
    {
        ProjectAccessEvaluator.Evaluate(WorkspaceRole.Member, ProjectVisibility.Workspace, null, []).Should().Be(ProjectRole.Editor);
    }

    [Fact]
    public void Members_cannot_see_private_projects_without_a_grant()
    {
        ProjectAccessEvaluator.Evaluate(WorkspaceRole.Member, ProjectVisibility.Private, null, []).Should().BeNull();
    }

    [Fact]
    public void The_highest_of_direct_and_team_grants_wins()
    {
        ProjectAccessEvaluator.Evaluate(WorkspaceRole.Member, ProjectVisibility.Private, ProjectRole.Viewer, [ProjectRole.Editor, ProjectRole.Viewer])
            .Should().Be(ProjectRole.Editor);
        ProjectAccessEvaluator.Evaluate(WorkspaceRole.Member, ProjectVisibility.Workspace, ProjectRole.Manager, [])
            .Should().Be(ProjectRole.Manager);
    }

    [Fact]
    public void A_grant_never_lowers_the_workspace_baseline()
    {
        ProjectAccessEvaluator.Evaluate(WorkspaceRole.Member, ProjectVisibility.Workspace, ProjectRole.Viewer, [])
            .Should().Be(ProjectRole.Editor);
    }

    [Fact]
    public void Workspace_viewers_stay_read_only_even_with_an_editor_grant()
    {
        ProjectAccessEvaluator.Evaluate(WorkspaceRole.Viewer, ProjectVisibility.Private, ProjectRole.Manager, [ProjectRole.Editor])
            .Should().Be(ProjectRole.Viewer);
        ProjectAccessEvaluator.Evaluate(WorkspaceRole.Viewer, ProjectVisibility.Workspace, null, [])
            .Should().Be(ProjectRole.Viewer);
        ProjectAccessEvaluator.Evaluate(WorkspaceRole.Viewer, ProjectVisibility.Private, null, [])
            .Should().BeNull();
    }
}
