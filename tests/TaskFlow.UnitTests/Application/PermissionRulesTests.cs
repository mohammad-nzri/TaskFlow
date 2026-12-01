using Microsoft.Extensions.DependencyInjection;
using TaskFlow.Application.Features.Comments;
using TaskFlow.Application.Features.Labels;
using TaskFlow.Application.Features.Projects;
using TaskFlow.Application.Features.Tasks;
using TaskFlow.Application.Features.Tasks.Commands;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Exceptions;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.UnitTests.Application;

/// <summary>
/// Permission checks inside the application services. The API also guards most routes, so these
/// tests call the services directly: each rule has to hold on its own.
/// </summary>
public sealed class PermissionRulesTests : IAsyncLifetime
{
    private readonly ApplicationHarness _app = new();
    private User _owner = null!;
    private User _member = null!;
    private User _other = null!;
    private User _viewer = null!;
    private Workspace _workspace = null!;
    private Project _web = null!;
    private Project _secret = null!;
    private TaskItem _webTask = null!;
    private TaskItem _secretTask = null!;

    public async Task InitializeAsync()
    {
        _owner = await _app.AddUserAsync("Owner");
        _member = await _app.AddUserAsync("Member");
        _other = await _app.AddUserAsync("Other");
        _viewer = await _app.AddUserAsync("Viewer");
        _workspace = await _app.AddWorkspaceAsync(_owner, (_member, WorkspaceRole.Member), (_other, WorkspaceRole.Member), (_viewer, WorkspaceRole.Viewer));

        List<BoardColumn> webColumns, secretColumns;
        (_web, webColumns) = await _app.AddProjectAsync(_workspace, "WEB", ProjectVisibility.Workspace, _owner);
        (_secret, secretColumns) = await _app.AddProjectAsync(_workspace, "SEC", ProjectVisibility.Private, _owner);
        _webTask = await _app.AddTaskAsync(_web, webColumns[0], 1, "Public task");
        _secretTask = await _app.AddTaskAsync(_secret, secretColumns[0], 1, "Secret task");
    }

    public Task DisposeAsync() => _app.DisposeAsync().AsTask();

    [Fact]
    public async Task A_task_is_only_found_through_its_own_workspace()
    {
        var elsewhere = await _app.AddWorkspaceAsync(_owner);

        var act = () => _app.AsAsync(_owner, sp => sp.GetRequiredService<TaskReader>().FindAsync(elsewhere.Id, _webTask.Id, CancellationToken.None));

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Only_the_author_or_a_project_manager_deletes_a_comment()
    {
        var comment = await _app.AsAsync(_member, sp => sp.GetRequiredService<ICommentService>()
            .AddAsync(_workspace.Id, _webTask.Id, new SaveCommentRequest("Mine")));

        var byOther = () => _app.AsAsync(_other, sp => sp.GetRequiredService<ICommentService>().DeleteAsync(_workspace.Id, _webTask.Id, comment.Id));
        await byOther.Should().ThrowAsync<ForbiddenException>();

        await _app.AsAsync(_owner, sp => sp.GetRequiredService<ICommentService>().DeleteAsync(_workspace.Id, _webTask.Id, comment.Id));
    }

    [Fact]
    public async Task Authors_cannot_delete_their_comments_once_the_project_is_archived()
    {
        var comment = await _app.AsAsync(_member, sp => sp.GetRequiredService<ICommentService>()
            .AddAsync(_workspace.Id, _webTask.Id, new SaveCommentRequest("Mine")));
        await _app.AsAsync(_owner, sp => sp.GetRequiredService<IProjectService>().SetArchivedAsync(_workspace.Id, _web.Id, true));

        var act = () => _app.AsAsync(_member, sp => sp.GetRequiredService<ICommentService>().DeleteAsync(_workspace.Id, _webTask.Id, comment.Id));

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("project_archived");
        (await _app.DbAsync(db => Task.FromResult(db.Comments.Count(c => c.Id == comment.Id)))).Should().Be(1);
    }

    [Fact]
    public async Task Authors_who_lost_the_right_to_comment_cannot_delete_their_comments()
    {
        await _app.AsAsync(_owner, sp => sp.GetRequiredService<IProjectService>()
            .SetMemberAsync(_workspace.Id, _secret.Id, _member.Id, new SetProjectMemberRequest(ProjectRole.Editor)));
        var comment = await _app.AsAsync(_member, sp => sp.GetRequiredService<ICommentService>()
            .AddAsync(_workspace.Id, _secretTask.Id, new SaveCommentRequest("Mine")));
        await _app.AsAsync(_owner, sp => sp.GetRequiredService<IProjectService>()
            .SetMemberAsync(_workspace.Id, _secret.Id, _member.Id, new SetProjectMemberRequest(ProjectRole.Viewer)));

        var act = () => _app.AsAsync(_member, sp => sp.GetRequiredService<ICommentService>().DeleteAsync(_workspace.Id, _secretTask.Id, comment.Id));

        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task Viewers_cannot_edit_checklists()
    {
        var act = () => _app.AsAsync(_viewer, sp => sp.GetRequiredService<IMediator>()
            .Send(new AddChecklistItemCommand(_workspace.Id, _webTask.Id, "Sneaky")));

        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task Project_managers_who_are_not_workspace_admins_cannot_delete_the_project()
    {
        await _app.DbAsync(async db =>
        {
            db.ProjectMembers.Add(new ProjectMember(_workspace.Id, _web.Id, _member.Id, ProjectRole.Manager));
            await db.SaveChangesAsync();
        });

        var act = () => _app.AsAsync(_member, sp => sp.GetRequiredService<IProjectService>().DeleteAsync(_workspace.Id, _web.Id));

        await act.Should().ThrowAsync<ForbiddenException>();
        (await _app.DbAsync(db => Task.FromResult(db.Projects.Any(p => p.Id == _web.Id)))).Should().BeTrue();
    }

    [Fact]
    public async Task Members_cannot_manage_labels()
    {
        var label = await _app.AsAsync(_owner, sp => sp.GetRequiredService<ILabelService>()
            .CreateAsync(_workspace.Id, new SaveLabelRequest("Bug", "#EF4444")));

        var create = () => _app.AsAsync(_member, sp => sp.GetRequiredService<ILabelService>().CreateAsync(_workspace.Id, new SaveLabelRequest("Mine", "#10B981")));
        var update = () => _app.AsAsync(_member, sp => sp.GetRequiredService<ILabelService>().UpdateAsync(_workspace.Id, label.Id, new SaveLabelRequest("Renamed", "#10B981")));
        var delete = () => _app.AsAsync(_member, sp => sp.GetRequiredService<ILabelService>().DeleteAsync(_workspace.Id, label.Id));

        await create.Should().ThrowAsync<ForbiddenException>();
        await update.Should().ThrowAsync<ForbiddenException>();
        await delete.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task A_task_cannot_be_assigned_to_someone_who_cannot_see_the_project()
    {
        var act = () => _app.AsAsync(_owner, sp => sp.GetRequiredService<IMediator>()
            .Send(new AssignTaskCommand(_workspace.Id, _secretTask.Id, _member.Id, null)));

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("invalid_assignee");
    }

    [Fact]
    public async Task The_last_project_manager_cannot_be_demoted()
    {
        await AddProjectMemberAsync(_member, ProjectRole.Manager);

        var act = () => _app.AsAsync(_owner, sp => sp.GetRequiredService<IProjectService>()
            .SetMemberAsync(_workspace.Id, _web.Id, _member.Id, new SetProjectMemberRequest(ProjectRole.Editor)));

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("last_manager");
    }

    [Fact]
    public async Task A_manager_can_be_demoted_while_another_one_remains()
    {
        await AddProjectMemberAsync(_member, ProjectRole.Manager);
        await AddProjectMemberAsync(_other, ProjectRole.Manager);

        var access = await _app.AsAsync(_owner, sp => sp.GetRequiredService<IProjectService>()
            .SetMemberAsync(_workspace.Id, _web.Id, _member.Id, new SetProjectMemberRequest(ProjectRole.Editor)));

        access.Should().NotBeNull();
        (await _app.DbAsync(db => Task.FromResult(db.ProjectMembers.Single(m => m.ProjectId == _web.Id && m.UserId == _member.Id).Role)))
            .Should().Be(ProjectRole.Editor);
    }

    private Task AddProjectMemberAsync(User user, ProjectRole role) => _app.DbAsync(async db =>
    {
        db.ProjectMembers.Add(new ProjectMember(_workspace.Id, _web.Id, user.Id, role));
        await db.SaveChangesAsync();
    });
}
