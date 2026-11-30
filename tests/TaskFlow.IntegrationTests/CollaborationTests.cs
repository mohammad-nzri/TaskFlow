using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using TaskFlow.IntegrationTests.Infrastructure;

namespace TaskFlow.IntegrationTests;

public sealed class CollaborationTests : IntegrationTestBase
{
    public CollaborationTests(PostgresFixture postgres) : base(postgres)
    {
    }

    private HubConnection CreateHub(string accessToken) => new HubConnectionBuilder()
        .WithUrl(new Uri(Factory.Server.BaseAddress, "/hubs/notifications"), options =>
        {
            options.AccessTokenProvider = () => Task.FromResult<string?>(accessToken);
            options.HttpMessageHandlerFactory = _ => Factory.Server.CreateHandler();
            options.Transports = HttpTransportType.LongPolling;
        })
        .Build();

    [SkippableFact]
    public async Task Comments_notify_the_assignee_and_show_up_in_the_history()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        var davidId = await UserIdAsync(sara, workspace.Id, David);
        var task = await ReadAsync<TaskResult>(await CreateTaskAsync(sara, workspace.Id, web.Id, new { title = "Review copy", assigneeId = davidId }));
        var before = await GetAsync<UnreadCount>(david, "/api/notifications/unread-count");

        var comment = await ReadAsync<CommentResult>(await sara.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{task.Id}/comments", new { body = "Please look at this today" }));

        comment.Author!.DisplayName.Should().Be("Sara Ahmadi");
        var notifications = await GetAsync<CursorPage<NotificationResult>>(david, "/api/notifications?unreadOnly=true");
        notifications.Items.Should().Contain(n => n.Type == "CommentAdded" && n.TaskId == task.Id);
        (await GetAsync<UnreadCount>(david, "/api/notifications/unread-count")).Count.Should().Be(before.Count + 1);

        var history = await GetAsync<CursorPage<ActivityResult>>(david, $"/api/workspaces/{workspace.Id}/tasks/{task.Id}/activity");
        history.Items.Select(a => a.Type).Should().Contain(["TaskCreated", "CommentAdded"]);
    }

    [SkippableFact]
    public async Task Mentions_notify_the_mentioned_member()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        using var lina = await ClientForAsync(Lina);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        var task = await ReadAsync<TaskResult>(await CreateTaskAsync(sara, workspace.Id, web.Id, new { title = "Mention test" }));

        await ReadAsync<CommentResult>(await sara.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{task.Id}/comments", new { body = "@Lina can you check the colours?" }));

        var notifications = await GetAsync<CursorPage<NotificationResult>>(lina, "/api/notifications");
        notifications.Items.Should().Contain(n => n.TaskId == task.Id);
    }

    [SkippableFact]
    public async Task Only_the_author_edits_a_comment()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        var task = (await BoardAsync(sara, workspace.Id, web.Id)).Columns[0].Tasks[0];
        var comment = await ReadAsync<CommentResult>(await sara.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{task.Id}/comments", new { body = "Mine" }));

        var response = await david.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{task.Id}/comments/{comment.Id}", new { body = "Hijacked" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [SkippableFact]
    public async Task Marking_all_read_clears_the_badge()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        var davidId = await UserIdAsync(sara, workspace.Id, David);
        await ReadAsync<TaskResult>(await CreateTaskAsync(sara, workspace.Id, web.Id, new { title = "Assigned", assigneeId = davidId }));

        (await GetAsync<UnreadCount>(david, "/api/notifications/unread-count")).Count.Should().BeGreaterThan(0);
        var after = await ReadAsync<UnreadCount>(await david.PostAsync("/api/notifications/read-all", null));

        after.Count.Should().Be(0);
    }

    [SkippableFact]
    public async Task Notifications_of_other_users_cannot_be_marked_read()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        var davidId = await UserIdAsync(sara, workspace.Id, David);
        await ReadAsync<TaskResult>(await CreateTaskAsync(sara, workspace.Id, web.Id, new { title = "Assigned", assigneeId = davidId }));
        var notification = (await GetAsync<CursorPage<NotificationResult>>(david, "/api/notifications")).Items[0];

        (await sara.PostAsync($"/api/notifications/{notification.Id}/read", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [SkippableFact]
    public async Task Assignment_is_pushed_live_to_the_assignee()
    {
        SkipWhenPostgresIsUnavailable();
        var davidAuth = await LoginAsync(David);
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");

        await using var hub = CreateHub(davidAuth.AccessToken);
        var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.On<JsonElement>("notification", n => received.TrySetResult(n));
        await hub.StartAsync();

        await ReadAsync<TaskResult>(await CreateTaskAsync(sara, workspace.Id, web.Id, new { title = "Live one", assigneeId = davidAuth.User.Id }));

        var notification = await received.Task.WaitAsync(TimeSpan.FromSeconds(15));
        notification.GetProperty("type").GetString().Should().Be("TaskAssigned");
    }

    [SkippableFact]
    public async Task Board_changes_are_pushed_to_project_watchers()
    {
        SkipWhenPostgresIsUnavailable();
        var linaAuth = await LoginAsync(Lina);
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var board = await BoardAsync(david, workspace.Id, web.Id);

        await using var hub = CreateHub(linaAuth.AccessToken);
        var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.On<JsonElement>("boardChanged", e => received.TrySetResult(e));
        await hub.StartAsync();
        await hub.InvokeAsync("JoinProject", workspace.Id, web.Id);

        (await MoveAsync(david, workspace.Id, board.Columns[0].Tasks[0], board.Columns[1].Id, 0)).EnsureSuccessStatusCode();

        var change = await received.Task.WaitAsync(TimeSpan.FromSeconds(15));
        change.GetProperty("projectId").GetGuid().Should().Be(web.Id);
    }

    [SkippableFact]
    public async Task Joining_the_group_of_a_hidden_project_is_refused()
    {
        SkipWhenPostgresIsUnavailable();
        var linaAuth = await LoginAsync(Lina);
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var mobile = await ProjectAsync(david, workspace.Id, "MOB");

        await using var hub = CreateHub(linaAuth.AccessToken);
        await hub.StartAsync();

        var act = () => hub.InvokeAsync("JoinProject", workspace.Id, mobile.Id);

        await act.Should().ThrowAsync<HubException>();
    }

    [SkippableFact]
    public async Task The_hub_requires_a_valid_token()
    {
        SkipWhenPostgresIsUnavailable();
        await using var hub = CreateHub("not-a-token");

        var act = () => hub.StartAsync();

        await act.Should().ThrowAsync<HttpRequestException>();
    }
}

public sealed record UnreadCount(int Count);
