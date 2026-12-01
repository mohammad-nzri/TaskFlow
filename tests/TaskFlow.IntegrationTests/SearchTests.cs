using System.Net;
using System.Net.Http.Json;
using TaskFlow.IntegrationTests.Infrastructure;

namespace TaskFlow.IntegrationTests;

public sealed class SearchTests : IntegrationTestBase
{
    public SearchTests(PostgresFixture postgres) : base(postgres)
    {
    }

    [SkippableFact]
    public async Task Text_search_matches_titles_case_insensitively()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);

        var page = await GetAsync<PagedResult<TaskSummaryResult>>(david, $"/api/workspaces/{workspace.Id}/tasks?search=DASHBOARD");

        page.Items.Select(t => t.Title).Should().Contain("Dashboard: task statistics widgets");
    }

    [SkippableFact]
    public async Task Wildcards_in_the_search_term_are_literal()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);

        var page = await GetAsync<PagedResult<TaskSummaryResult>>(david, $"/api/workspaces/{workspace.Id}/tasks?search=%25");

        page.TotalCount.Should().Be(0);
    }

    [SkippableFact]
    public async Task Filters_by_assignee_priority_and_status()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);

        var mine = await GetAsync<PagedResult<TaskSummaryResult>>(david, $"/api/workspaces/{workspace.Id}/tasks?assignedToMe=true&pageSize=100");
        var urgent = await GetAsync<PagedResult<TaskSummaryResult>>(david, $"/api/workspaces/{workspace.Id}/tasks?priority=Urgent&pageSize=100");
        var open = await GetAsync<PagedResult<TaskSummaryResult>>(david, $"/api/workspaces/{workspace.Id}/tasks?includeCompleted=false&pageSize=100");
        var done = await GetAsync<PagedResult<TaskSummaryResult>>(david, $"/api/workspaces/{workspace.Id}/tasks?status=Done&pageSize=100");

        mine.Items.Should().NotBeEmpty().And.OnlyContain(t => t.Assignee!.DisplayName == "David Chen");
        urgent.Items.Should().NotBeEmpty().And.OnlyContain(t => t.Priority == "Urgent");
        open.Items.Should().NotContain(t => t.ColumnCategory == "Done");
        done.Items.Should().NotBeEmpty().And.OnlyContain(t => t.ColumnCategory == "Done");
    }

    [SkippableFact]
    public async Task Overdue_lists_open_tasks_past_their_due_date()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);

        var page = await GetAsync<PagedResult<TaskSummaryResult>>(sara, $"/api/workspaces/{workspace.Id}/tasks?overdue=true&pageSize=100");

        page.Items.Should().NotBeEmpty();
        page.Items.Should().OnlyContain(t => t.DueDate < DateTimeOffset.UtcNow && t.ColumnCategory != "Done");
    }

    [SkippableFact]
    public async Task Sorting_is_stable_and_pages_do_not_overlap()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);

        var all = new List<TaskSummaryResult>();
        PagedResult<TaskSummaryResult> page;
        var number = 1;
        do
        {
            page = await GetAsync<PagedResult<TaskSummaryResult>>(sara, $"/api/workspaces/{workspace.Id}/tasks?sortBy=Priority&descending=true&page={number++}&pageSize=4");
            all.AddRange(page.Items);
        }
        while (page.HasNext);

        all.Should().HaveCount((int)page.TotalCount);
        all.Select(t => t.Id).Should().OnlyHaveUniqueItems();
        var order = new[] { "Urgent", "High", "Medium", "Low" };
        all.Select(t => Array.IndexOf(order, t.Priority)).Should().BeInAscendingOrder();
    }

    [SkippableFact]
    public async Task Sorting_by_due_date_puts_tasks_without_one_last()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);

        var page = await GetAsync<PagedResult<TaskSummaryResult>>(sara, $"/api/workspaces/{workspace.Id}/tasks?sortBy=DueDate&descending=false&pageSize=100");

        var withDue = page.Items.TakeWhile(t => t.DueDate is not null).ToList();
        withDue.Select(t => t.DueDate).Should().BeInAscendingOrder();
        page.Items.Skip(withDue.Count).Should().OnlyContain(t => t.DueDate == null);
    }

    [SkippableFact]
    public async Task Page_size_is_capped()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);

        var response = await sara.GetAsync($"/api/workspaces/{workspace.Id}/tasks?pageSize=10000");

        if (response.StatusCode == HttpStatusCode.OK)
            (await ReadAsync<PagedResult<TaskSummaryResult>>(response)).PageSize.Should().BeLessThanOrEqualTo(100);
        else
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [SkippableFact]
    public async Task Activity_uses_cursor_paging_without_gaps()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");

        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            var url = $"/api/workspaces/{workspace.Id}/projects/{web.Id}/activity?limit=4" + (cursor is null ? string.Empty : $"&cursor={cursor}");
            var page = await GetAsync<CursorPage<ActivityResult>>(sara, url);
            seen.AddRange(page.Items.Select(a => a.Id));
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        seen.Should().OnlyHaveUniqueItems();
        seen.Count.Should().BeGreaterThan(8);
    }

    [SkippableFact]
    public async Task A_garbage_cursor_is_rejected()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");

        var response = await sara.GetAsync($"/api/workspaces/{workspace.Id}/projects/{web.Id}/activity?cursor=%%%");

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ProblemCodeAsync(response)).Should().Be("invalid_cursor");
    }

    [SkippableTheory]
    [InlineData("tasks")]
    [InlineData("projects")]
    [InlineData("audit-logs")]
    public async Task Absurd_page_numbers_are_rejected_instead_of_crashing(string resource)
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);

        var response = await sara.GetAsync($"/api/workspaces/{workspace.Id}/{resource}?page={int.MaxValue}&pageSize=50");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [SkippableFact]
    public async Task A_move_without_a_version_is_a_validation_error()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        var board = await BoardAsync(sara, workspace.Id, web.Id);
        var card = board.Columns[0].Tasks[0];

        var response = await sara.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{card.Id}/move", new { columnId = board.Columns[1].Id, index = 0 });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
