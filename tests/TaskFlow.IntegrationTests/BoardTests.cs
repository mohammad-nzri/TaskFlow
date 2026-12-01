using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TaskFlow.IntegrationTests.Infrastructure;

namespace TaskFlow.IntegrationTests;

public sealed class BoardTests : IntegrationTestBase
{
    public BoardTests(PostgresFixture postgres) : base(postgres)
    {
    }

    [SkippableFact]
    public async Task New_projects_get_the_four_default_columns()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);

        var project = await ReadAsync<ProjectResult>(await david.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/projects", new { name = "Ops", key = "OPS" }));
        var board = await BoardAsync(david, workspace.Id, project.Id);

        board.Columns.Select(c => c.Name).Should().Equal("Todo", "In progress", "Review", "Done");
        project.MyRole.Should().Be("Manager", "the creator manages the project");
    }

    [SkippableFact]
    public async Task Duplicate_project_keys_conflict()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);

        var response = await sara.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/projects", new { name = "Again", key = "WEB" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [SkippableFact]
    public async Task Moving_a_card_between_columns_places_it_at_the_requested_index()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var board = await BoardAsync(david, workspace.Id, web.Id);
        var card = board.Columns[0].Tasks[0];
        var target = board.Columns[1];

        var response = await MoveAsync(david, workspace.Id, card, target.Id, 1);
        var after = await BoardAsync(david, workspace.Id, web.Id);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        after.Columns[1].Tasks.Select(t => t.Id).Should().Equal(target.Tasks[0].Id, card.Id, target.Tasks[1].Id, target.Tasks[2].Id);
        after.Columns[0].Tasks.Should().NotContain(t => t.Id == card.Id);
    }

    [SkippableFact]
    public async Task Moving_to_done_completes_the_task_and_back_reopens_it()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var board = await BoardAsync(david, workspace.Id, web.Id);
        var card = board.Columns[0].Tasks[0];

        var done = await ReadAsync<TaskResult>(await MoveAsync(david, workspace.Id, card, board.Columns[3].Id, 0));
        var reopened = await ReadAsync<TaskResult>(await david.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{card.Id}/move",
            new { columnId = board.Columns[0].Id, index = 0, version = done.Version }));

        done.CompletedAt.Should().NotBeNull();
        done.ColumnCategory.Should().Be("Done");
        reopened.CompletedAt.Should().BeNull();
    }

    [SkippableFact]
    public async Task A_stale_version_is_rejected_with_409()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var board = await BoardAsync(david, workspace.Id, web.Id);
        var card = board.Columns[0].Tasks[0];

        (await MoveAsync(sara, workspace.Id, card, board.Columns[1].Id, 0)).StatusCode.Should().Be(HttpStatusCode.OK);
        var stale = await MoveAsync(david, workspace.Id, card, board.Columns[2].Id, 0);
        var staleEdit = await david.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{card.Id}",
            new { title = "Renamed", priority = "Low", version = card.Version });

        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ProblemCodeAsync(stale)).Should().Be("concurrency_conflict");
        staleEdit.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [SkippableFact]
    public async Task Parallel_moves_of_the_same_card_have_exactly_one_winner()
    {
        SkipWhenPostgresIsUnavailable();
        var token = (await LoginAsync(David)).AccessToken;
        using var david = CreateClient(token);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var board = await BoardAsync(david, workspace.Id, web.Id);
        var card = board.Columns[0].Tasks[0];

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            using var client = CreateClient(token);
            return await MoveAsync(client, workspace.Id, card, board.Columns[1 + (i % 3)].Id, 0);
        }));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(5);
    }

    [SkippableFact]
    public async Task Parallel_moves_of_different_cards_keep_a_consistent_order()
    {
        SkipWhenPostgresIsUnavailable();
        var token = (await LoginAsync(David)).AccessToken;
        using var david = CreateClient(token);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var board = await BoardAsync(david, workspace.Id, web.Id);
        var cards = board.Columns[0].Tasks.Concat(board.Columns[2].Tasks).ToList();
        var target = board.Columns[1];

        var responses = await Task.WhenAll(cards.Select(async card =>
        {
            using var client = CreateClient(token);
            return await MoveAsync(client, workspace.Id, card, target.Id, 0);
        }));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);
        var after = await BoardAsync(david, workspace.Id, web.Id);
        var column = after.Columns[1].Tasks;
        column.Should().HaveCount(target.Tasks.Count + cards.Count);
        column.Select(t => t.Position).Should().OnlyHaveUniqueItems().And.BeInAscendingOrder();
    }

    [SkippableFact]
    public async Task Many_moves_into_the_same_gap_rebalance_without_losing_order()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var board = await BoardAsync(david, workspace.Id, web.Id);
        var todo = board.Columns[0];
        var a = todo.Tasks[0];
        var b = todo.Tasks[1];

        // Bounce two cards into slot 1 over and over: each move halves the gap after the first card.
        for (var i = 0; i < 60; i++)
        {
            var current = await BoardAsync(david, workspace.Id, web.Id);
            var mover = current.Columns[0].Tasks.Single(t => t.Id == (i % 2 == 0 ? a.Id : b.Id));
            (await MoveAsync(david, workspace.Id, mover, todo.Id, 1)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var after = (await BoardAsync(david, workspace.Id, web.Id)).Columns[0].Tasks;
        after.Select(t => t.Position).Should().OnlyHaveUniqueItems().And.BeInAscendingOrder();
        after.Should().HaveCount(todo.Tasks.Count);
        after[1].Id.Should().Be(b.Id, "the last move put b at index 1");
    }

    [SkippableFact]
    public async Task Task_numbers_stay_unique_under_parallel_creates()
    {
        SkipWhenPostgresIsUnavailable();
        var token = (await LoginAsync(David)).AccessToken;
        using var david = CreateClient(token);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");

        var created = await Task.WhenAll(Enumerable.Range(0, 10).Select(async i =>
        {
            using var client = CreateClient(token);
            return await ReadAsync<TaskResult>(await CreateTaskAsync(client, workspace.Id, web.Id, new { title = $"Parallel {i}" }));
        }));

        created.Select(t => t.Number).Should().OnlyHaveUniqueItems();
        created.Select(t => t.Key).Should().OnlyContain(k => k.StartsWith("WEB-"));
    }

    [SkippableFact]
    public async Task Parallel_creates_in_one_column_get_distinct_positions()
    {
        SkipWhenPostgresIsUnavailable();
        var token = (await LoginAsync(David)).AccessToken;
        using var david = CreateClient(token);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var column = (await BoardAsync(david, workspace.Id, web.Id)).Columns[0];

        await Task.WhenAll(Enumerable.Range(0, 20).Select(async i =>
        {
            using var client = CreateClient(token);
            (await CreateTaskAsync(client, workspace.Id, web.Id, new { title = $"Parallel {i}", columnId = column.Id }))
                .EnsureSuccessStatusCode();
        }));

        var after = (await BoardAsync(david, workspace.Id, web.Id)).Columns[0].Tasks;
        after.Should().HaveCount(column.Tasks.Count + 20);
        after.Select(t => t.Position).Should().OnlyHaveUniqueItems();
    }

    [SkippableFact]
    public async Task Columns_with_tasks_cannot_be_deleted()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        var board = await BoardAsync(sara, workspace.Id, web.Id);

        var response = await sara.DeleteAsync($"/api/workspaces/{workspace.Id}/projects/{web.Id}/columns/{board.Columns[0].Id}");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ProblemCodeAsync(response)).Should().Be("column_not_empty");
    }

    [SkippableFact]
    public async Task Assignees_must_be_able_to_see_the_project()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var mobile = await ProjectAsync(david, workspace.Id, "MOB");
        var lina = await UserIdAsync(david, workspace.Id, Lina);

        var response = await CreateTaskAsync(david, workspace.Id, mobile.Id, new { title = "For Lina", assigneeId = lina });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ProblemCodeAsync(response)).Should().Be("invalid_assignee");
    }

    [SkippableFact]
    public async Task Checklist_items_update_the_card_progress()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var task = await ReadAsync<TaskResult>(await CreateTaskAsync(david, workspace.Id, web.Id, new { title = "With checklist" }));

        await ReadAsync<TaskResult>(await david.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{task.Id}/checklist", new { text = "One" }));
        var withTwo = await ReadAsync<TaskResult>(await david.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{task.Id}/checklist", new { text = "Two" }));
        await ReadAsync<TaskResult>(await david.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{task.Id}/checklist/{withTwo.Checklist[0].Id}", new { text = "One", isDone = true }));

        var card = (await BoardAsync(david, workspace.Id, web.Id)).Columns[0].Tasks.Single(t => t.Id == task.Id);
        card.ChecklistDone.Should().Be(1);
        card.ChecklistTotal.Should().Be(2);
    }

    [SkippableFact]
    public async Task Deleting_a_task_removes_it_and_keeps_its_history()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var task = await ReadAsync<TaskResult>(await CreateTaskAsync(david, workspace.Id, web.Id, new { title = "Short lived" }));

        (await david.DeleteAsync($"/api/workspaces/{workspace.Id}/tasks/{task.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await david.GetAsync($"/api/workspaces/{workspace.Id}/tasks/{task.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var activity = await GetAsync<CursorPage<ActivityResult>>(david, $"/api/workspaces/{workspace.Id}/projects/{web.Id}/activity");
        activity.Items.Should().Contain(a => a.Type == "TaskDeleted" && a.TaskId == task.Id);
        (await Factory.DbAsync(db => db.Activities.CountAsync(a => a.TaskId == task.Id))).Should().BeGreaterThan(1);
    }
}
