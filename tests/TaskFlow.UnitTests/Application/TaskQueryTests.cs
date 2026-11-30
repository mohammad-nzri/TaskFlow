using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using TaskFlow.Application.Features.Tasks;
using TaskFlow.Application.Features.Tasks.Commands;
using TaskFlow.Application.Features.Tasks.Queries;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Domain.Exceptions;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.UnitTests.Application;

public sealed class TaskQueryTests : IAsyncLifetime
{
    private readonly ApplicationHarness _app = new();
    private User _owner = null!;
    private User _member = null!;
    private User _viewer = null!;
    private Workspace _workspace = null!;
    private Project _web = null!;
    private Project _secret = null!;
    private List<BoardColumn> _webColumns = null!;

    public async Task InitializeAsync()
    {
        _owner = await _app.AddUserAsync("Owner");
        _member = await _app.AddUserAsync("Member");
        _viewer = await _app.AddUserAsync("Viewer");
        _workspace = await _app.AddWorkspaceAsync(_owner, (_member, WorkspaceRole.Member), (_viewer, WorkspaceRole.Viewer));

        (_web, _webColumns) = await _app.AddProjectAsync(_workspace, "WEB", ProjectVisibility.Workspace, _owner);
        List<BoardColumn> secretColumns;
        (_secret, secretColumns) = await _app.AddProjectAsync(_workspace, "SEC", ProjectVisibility.Private, _owner);

        await _app.AddTaskAsync(_web, _webColumns[0], 1, "Design login page", TaskPriority.High, _member, _app.Clock.GetUtcNow().AddDays(-1));
        await _app.AddTaskAsync(_web, _webColumns[1], 2, "Build login API", TaskPriority.Urgent, _owner);
        await _app.AddTaskAsync(_web, _webColumns[3], 3, "Write release notes", TaskPriority.Low, _member, _app.Clock.GetUtcNow().AddDays(-3));
        await _app.AddTaskAsync(_web, _webColumns[0], 4, "Pick brand colours", TaskPriority.Medium);
        await _app.AddTaskAsync(_secret, secretColumns[0], 1, "Secret login experiment", TaskPriority.Urgent, _owner);
    }

    private Task<T> Send<T>(User user, IRequest<T> request) =>
        _app.AsAsync(user, sp => sp.GetRequiredService<IMediator>().Send(request));

    [Fact]
    public async Task Search_hides_private_projects_the_caller_has_no_access_to()
    {
        var asMember = await Send(_member, new SearchTasksQuery(_workspace.Id, Search: "login"));
        var asOwner = await Send(_owner, new SearchTasksQuery(_workspace.Id, Search: "login"));

        asMember.Items.Select(t => t.Title).Should().BeEquivalentTo("Design login page", "Build login API");
        asOwner.TotalCount.Should().Be(3);
    }

    [Fact]
    public async Task Search_is_case_insensitive()
    {
        var page = await Send(_member, new SearchTasksQuery(_workspace.Id, Search: "LOGIN"));
        page.TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task Filters_combine()
    {
        var page = await Send(_member, new SearchTasksQuery(_workspace.Id, AssigneeId: _member.Id, IncludeCompleted: false));

        page.Items.Should().ContainSingle().Which.Title.Should().Be("Design login page");
    }

    [Fact]
    public async Task Overdue_ignores_completed_tasks()
    {
        var page = await Send(_member, new SearchTasksQuery(_workspace.Id, Overdue: true));

        page.Items.Select(t => t.Title).Should().Equal("Design login page");
    }

    [Fact]
    public async Task Unassigned_and_status_filters_work()
    {
        (await Send(_member, new SearchTasksQuery(_workspace.Id, Unassigned: true))).Items.Select(t => t.Title).Should().Equal("Pick brand colours");
        (await Send(_member, new SearchTasksQuery(_workspace.Id, Status: ColumnCategory.Done))).Items.Select(t => t.Title).Should().Equal("Write release notes");
    }

    [Fact]
    public async Task Sorting_by_priority_puts_urgent_first_and_paging_reports_totals()
    {
        var first = await Send(_member, new SearchTasksQuery(_workspace.Id, SortBy: TaskSortField.Priority, Descending: true, PageSize: 2));
        var second = await Send(_member, new SearchTasksQuery(_workspace.Id, SortBy: TaskSortField.Priority, Descending: true, Page: 2, PageSize: 2));

        first.Items.Select(t => t.Priority).Should().Equal(TaskPriority.Urgent, TaskPriority.High);
        second.Items.Select(t => t.Priority).Should().Equal(TaskPriority.Medium, TaskPriority.Low);
        first.TotalCount.Should().Be(4);
        first.TotalPages.Should().Be(2);
        first.HasNext.Should().BeTrue();
        second.HasNext.Should().BeFalse();
    }

    [Fact]
    public async Task Board_lists_columns_in_order_with_cards_by_position()
    {
        var board = await Send(_member, new GetBoardQuery(_workspace.Id, _web.Id));

        board.Columns.Select(c => c.Category).Should().Equal(ColumnCategory.Todo, ColumnCategory.InProgress, ColumnCategory.Review, ColumnCategory.Done);
        board.Columns[0].Tasks.Select(t => t.Title).Should().Equal("Design login page", "Pick brand colours");
        board.MyRole.Should().Be(ProjectRole.Editor);
    }

    [Fact]
    public async Task The_cached_board_still_reports_each_callers_own_role()
    {
        (await Send(_member, new GetBoardQuery(_workspace.Id, _web.Id))).MyRole.Should().Be(ProjectRole.Editor);
        (await Send(_viewer, new GetBoardQuery(_workspace.Id, _web.Id))).MyRole.Should().Be(ProjectRole.Viewer);
        (await Send(_owner, new GetBoardQuery(_workspace.Id, _web.Id))).MyRole.Should().Be(ProjectRole.Manager);
    }

    [Fact]
    public async Task Private_boards_are_not_found_for_members_without_access()
    {
        var act = () => Send(_member, new GetBoardQuery(_workspace.Id, _secret.Id));
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Viewers_cannot_edit_tasks()
    {
        var task = (await Send(_viewer, new SearchTasksQuery(_workspace.Id, Search: "colours"))).Items.Single();

        var act = () => Send(_viewer, new UpdateTaskCommand(_workspace.Id, task.Id, "Renamed", null, TaskPriority.Low, null, null, null));

        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task Moving_a_card_updates_the_board_and_notifies_the_project_group()
    {
        var board = await Send(_member, new GetBoardQuery(_workspace.Id, _web.Id));
        var card = board.Columns[0].Tasks[1];

        var moved = await Send(_member, new MoveTaskCommand(_workspace.Id, card.Id, board.Columns[1].Id, 0, card.Version));
        var after = await Send(_member, new GetBoardQuery(_workspace.Id, _web.Id));

        moved.ColumnCategory.Should().Be(ColumnCategory.InProgress);
        after.Columns[1].Tasks[0].Id.Should().Be(card.Id, "the cached board must be invalidated by the move");
        after.Columns[0].Tasks.Should().NotContain(t => t.Id == card.Id);
        await _app.Realtime.Received().ToProjectAsync(_web.Id, "boardChanged", Arg.Any<object>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Moving_to_the_top_places_the_card_before_the_first_one()
    {
        var board = await Send(_member, new GetBoardQuery(_workspace.Id, _web.Id));
        var last = board.Columns[0].Tasks[^1];

        await Send(_member, new MoveTaskCommand(_workspace.Id, last.Id, board.Columns[0].Id, 0, last.Version));
        var after = await Send(_member, new GetBoardQuery(_workspace.Id, _web.Id));

        after.Columns[0].Tasks[0].Id.Should().Be(last.Id);
    }

    [Fact]
    public async Task Invalid_commands_are_rejected_before_reaching_the_handler()
    {
        var act = () => Send(_member, new UpdateTaskCommand(_workspace.Id, Guid.NewGuid(), "", null, TaskPriority.Low, null, null, null));

        var error = await act.Should().ThrowAsync<FluentValidation.ValidationException>();
        error.Which.Errors.Should().Contain(e => e.PropertyName == "Title");
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();
}
