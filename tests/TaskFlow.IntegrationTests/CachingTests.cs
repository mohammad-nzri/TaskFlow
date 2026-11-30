using System.Net;
using System.Net.Http.Json;
using TaskFlow.IntegrationTests.Infrastructure;

namespace TaskFlow.IntegrationTests;

/// <summary>
/// Every write must be visible on the next read even though boards, labels and access lookups are
/// cached. Runs against Redis when <c>TASKFLOW_TEST_REDIS</c> is set, otherwise the in-memory cache.
/// </summary>
public sealed class CachingTests : IntegrationTestBase
{
    public CachingTests(PostgresFixture postgres) : base(postgres)
    {
    }

    [SkippableFact]
    public async Task A_new_task_appears_on_the_cached_board()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        await BoardAsync(david, workspace.Id, web.Id);

        var task = await ReadAsync<TaskResult>(await CreateTaskAsync(david, workspace.Id, web.Id, new { title = "Fresh card" }));

        (await BoardAsync(david, workspace.Id, web.Id)).Columns[0].Tasks.Should().Contain(t => t.Id == task.Id);
    }

    [SkippableFact]
    public async Task Edits_comments_and_deletes_refresh_the_cached_board()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var card = (await BoardAsync(david, workspace.Id, web.Id)).Columns[0].Tasks[0];

        await ReadAsync<TaskResult>(await david.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{card.Id}",
            new { title = "Renamed card", priority = "Urgent", version = card.Version }));
        var renamed = (await BoardAsync(david, workspace.Id, web.Id)).Columns[0].Tasks.Single(t => t.Id == card.Id);

        var comment = await ReadAsync<CommentResult>(await david.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{card.Id}/comments", new { body = "Counting" }));
        var commented = (await BoardAsync(david, workspace.Id, web.Id)).Columns[0].Tasks.Single(t => t.Id == card.Id);

        (await david.DeleteAsync($"/api/workspaces/{workspace.Id}/tasks/{card.Id}/comments/{comment.Id}")).EnsureSuccessStatusCode();
        var uncommented = (await BoardAsync(david, workspace.Id, web.Id)).Columns[0].Tasks.Single(t => t.Id == card.Id);

        (await david.DeleteAsync($"/api/workspaces/{workspace.Id}/tasks/{card.Id}")).EnsureSuccessStatusCode();
        var afterDelete = await BoardAsync(david, workspace.Id, web.Id);

        renamed.Title.Should().Be("Renamed card");
        renamed.Priority.Should().Be("Urgent");
        commented.CommentCount.Should().Be(card.CommentCount + 1);
        uncommented.CommentCount.Should().Be(card.CommentCount);
        afterDelete.Columns.SelectMany(c => c.Tasks).Should().NotContain(t => t.Id == card.Id);
    }

    [SkippableFact]
    public async Task Renaming_a_label_refreshes_every_board_that_shows_it()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        var mobile = await ProjectAsync(sara, workspace.Id, "MOB");
        await BoardAsync(sara, workspace.Id, web.Id);
        await BoardAsync(sara, workspace.Id, mobile.Id);
        var frontend = (await GetAsync<List<LabelResult>>(sara, $"/api/workspaces/{workspace.Id}/labels")).Single(l => l.Name == "Frontend");

        (await sara.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/labels/{frontend.Id}", new { name = "Web UI", color = frontend.Color })).EnsureSuccessStatusCode();

        foreach (var project in new[] { web, mobile })
        {
            var labels = (await BoardAsync(sara, workspace.Id, project.Id)).Columns.SelectMany(c => c.Tasks).SelectMany(t => t.Labels);
            labels.Should().Contain(l => l.Name == "Web UI").And.NotContain(l => l.Name == "Frontend");
        }
    }

    [SkippableFact]
    public async Task Project_changes_refresh_the_cached_board_header()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        await BoardAsync(sara, workspace.Id, web.Id);

        (await sara.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/projects/{web.Id}",
            new { name = "Website 2.0", color = "#000000", visibility = "Workspace" })).EnsureSuccessStatusCode();

        (await BoardAsync(sara, workspace.Id, web.Id)).ProjectName.Should().Be("Website 2.0");
    }

    [SkippableFact]
    public async Task Making_a_project_private_hides_it_right_away()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        using var lina = await ClientForAsync(Lina);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        await BoardAsync(lina, workspace.Id, web.Id);

        (await sara.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/projects/{web.Id}",
            new { name = "Website Redesign", color = "#6366F1", visibility = "Private" })).EnsureSuccessStatusCode();

        (await lina.GetAsync($"/api/workspaces/{workspace.Id}/projects/{web.Id}/board")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [SkippableFact]
    public async Task Team_membership_changes_update_project_access()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(sara);
        var mobile = await ProjectAsync(david, workspace.Id, "MOB");
        await BoardAsync(david, workspace.Id, mobile.Id);
        var engineering = (await GetAsync<List<TeamResult>>(sara, $"/api/workspaces/{workspace.Id}/teams")).Single(t => t.Name == "Engineering");
        var davidId = await UserIdAsync(sara, workspace.Id, David);

        (await sara.DeleteAsync($"/api/workspaces/{workspace.Id}/teams/{engineering.Id}/members/{davidId}")).EnsureSuccessStatusCode();

        (await david.GetAsync($"/api/workspaces/{workspace.Id}/projects/{mobile.Id}/board")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
