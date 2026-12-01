using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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

    // Over WebSockets the connection outlives the authenticated request that opened it, so token checks
    // on each HTTP request (which long polling gets for free) do not apply.
    private HubConnection CreateWebSocketHub(string accessToken) => new HubConnectionBuilder()
        .WithUrl(new Uri(Factory.Server.BaseAddress, "/hubs/notifications"), options =>
        {
            options.AccessTokenProvider = () => Task.FromResult<string?>(accessToken);
            options.HttpMessageHandlerFactory = _ => Factory.Server.CreateHandler();
            options.Transports = HttpTransportType.WebSockets;
            options.WebSocketFactory = (context, cancellationToken) =>
            {
                var separator = string.IsNullOrEmpty(context.Uri.Query) ? "?" : "&";
                var uri = new Uri($"{context.Uri}{separator}access_token={Uri.EscapeDataString(accessToken)}");
                return new ValueTask<System.Net.WebSockets.WebSocket>(Factory.Server.CreateWebSocketClient().ConnectAsync(uri, cancellationToken));
            };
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

    [SkippableFact]
    public async Task A_removed_member_stops_receiving_live_updates()
    {
        SkipWhenPostgresIsUnavailable();
        var linaAuth = await LoginAsync(Lina);
        var davidAuth = await LoginAsync(David);
        using var sara = await ClientForAsync(Sara);
        using var david = CreateClient(davidAuth.AccessToken);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        var board = await BoardAsync(sara, workspace.Id, web.Id);
        var linaId = linaAuth.User.Id;

        await using var linaHub = CreateHub(linaAuth.AccessToken);
        var linaEvents = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var removed = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        linaHub.On<JsonElement>("boardChanged", _ => linaEvents.Enqueue("boardChanged"));
        linaHub.On<JsonElement>("projectChanged", _ => linaEvents.Enqueue("projectChanged"));
        linaHub.On<JsonElement>("membershipChanged", e => removed.TrySetResult(e));
        await linaHub.StartAsync();
        await linaHub.InvokeAsync("JoinWorkspace", workspace.Id);
        await linaHub.InvokeAsync("JoinProject", workspace.Id, web.Id);

        await using var davidHub = CreateHub(davidAuth.AccessToken);
        var davidSaw = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        davidHub.On<JsonElement>("boardChanged", e => davidSaw.TrySetResult(e));
        await davidHub.StartAsync();
        await davidHub.InvokeAsync("JoinProject", workspace.Id, web.Id);

        (await sara.DeleteAsync($"/api/workspaces/{workspace.Id}/members/{linaId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await removed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await Task.Delay(300);
        linaEvents.Clear();

        (await MoveAsync(david, workspace.Id, board.Columns[0].Tasks[0], board.Columns[1].Id, 0)).EnsureSuccessStatusCode();
        await davidSaw.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await Task.Delay(1000);

        linaEvents.Should().BeEmpty("a removed member must not keep receiving the project's live updates");
        var rejoin = () => linaHub.InvokeAsync("JoinProject", workspace.Id, web.Id);
        await rejoin.Should().ThrowAsync<HubException>();
    }

    [SkippableFact]
    public async Task Changes_to_a_private_project_reach_only_people_who_can_see_it()
    {
        SkipWhenPostgresIsUnavailable();
        var linaAuth = await LoginAsync(Lina);
        var saraAuth = await LoginAsync(Sara);
        using var sara = CreateClient(saraAuth.AccessToken);
        var workspace = await DemoWorkspaceAsync(sara);
        var hidden = await ReadAsync<ProjectResult>(await sara.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/projects",
            new { name = "Board Pack", key = "BRD", visibility = "Private" }));

        await using var linaHub = CreateHub(linaAuth.AccessToken);
        var linaEvents = new System.Collections.Concurrent.ConcurrentQueue<string>();
        linaHub.On<JsonElement>("projectChanged", e => linaEvents.Enqueue(e.GetRawText()));
        await linaHub.StartAsync();
        await linaHub.InvokeAsync("JoinWorkspace", workspace.Id);

        await using var saraHub = CreateHub(saraAuth.AccessToken);
        var saraSaw = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        saraHub.On<JsonElement>("projectChanged", e => saraSaw.TrySetResult(e));
        await saraHub.StartAsync();
        await saraHub.InvokeAsync("JoinWorkspace", workspace.Id);

        (await sara.PostAsync($"/api/workspaces/{workspace.Id}/projects/{hidden.Id}/archive", null)).EnsureSuccessStatusCode();
        await saraSaw.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await Task.Delay(1000);

        linaEvents.Should().BeEmpty("a member who cannot see a private project must not learn that it changed");
    }

    [SkippableFact]
    public async Task Signing_out_everywhere_closes_open_hub_connections()
    {
        SkipWhenPostgresIsUnavailable();
        var auth = await LoginAsync(David);
        using var david = CreateClient(auth.AccessToken);

        await using var hub = CreateWebSocketHub(auth.AccessToken);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.Closed += _ =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };
        await hub.StartAsync();

        (await david.PostAsync("/api/auth/logout-all", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await closed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        hub.State.Should().Be(HubConnectionState.Disconnected);
    }

    [SkippableFact]
    public async Task Hub_calls_are_refused_once_the_session_was_ended_elsewhere()
    {
        SkipWhenPostgresIsUnavailable();
        var auth = await LoginAsync(David);
        using var david = CreateClient(auth.AccessToken);
        var workspace = await DemoWorkspaceAsync(david);

        await using var hub = CreateWebSocketHub(auth.AccessToken);
        await hub.StartAsync();
        await hub.InvokeAsync("JoinWorkspace", workspace.Id);

        // As if another API instance had rotated the stamp: no event reaches this instance.
        await Factory.DbAsync(db => db.Users.Where(u => u.Id == auth.User.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.SecurityStamp, "rotated-elsewhere")));
        await using (var scope = Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TaskFlow.Application.Caching.ICacheBase>().RemoveAsync(TaskFlow.Application.Caching.CacheKeys.UserStamp(auth.User.Id));

        var act = () => hub.InvokeAsync("JoinWorkspace", workspace.Id);

        await act.Should().ThrowAsync<Exception>();
    }

    [SkippableFact]
    public async Task Removing_a_member_clears_their_inbox_and_open_assignments_in_the_workspace()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        var linaId = await UserIdAsync(sara, workspace.Id, Lina);
        var task = await ReadAsync<TaskResult>(await CreateTaskAsync(sara, workspace.Id, web.Id, new { title = "For Lina", assigneeId = linaId }));
        (await Factory.DbAsync(db => db.Notifications.CountAsync(n => n.UserId == linaId && n.WorkspaceId == workspace.Id))).Should().BeGreaterThan(0);

        (await sara.DeleteAsync($"/api/workspaces/{workspace.Id}/members/{linaId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await Factory.DbAsync(db => db.Notifications.CountAsync(n => n.UserId == linaId && n.WorkspaceId == workspace.Id))).Should().Be(0);
        (await Factory.DbAsync(db => db.Tasks.CountAsync(t => t.WorkspaceId == workspace.Id && t.AssigneeId == linaId && t.CompletedAt == null))).Should().Be(0);
        var reloaded = await GetAsync<TaskResult>(sara, $"/api/workspaces/{workspace.Id}/tasks/{task.Id}");
        reloaded.Assignee.Should().BeNull();
    }

    [SkippableFact]
    public async Task Comments_do_not_notify_an_assignee_who_lost_access_to_the_project()
    {
        SkipWhenPostgresIsUnavailable();
        using var alex = await ClientForAsync(ApiFactory.AdminEmail);
        var workspace = await DemoWorkspaceAsync(alex);
        var mobile = await ProjectAsync(alex, workspace.Id, "MOB");
        var omidId = await UserIdAsync(alex, workspace.Id, Omid);
        var engineering = (await GetAsync<List<TeamResult>>(alex, $"/api/workspaces/{workspace.Id}/teams")).Single(t => t.Name == "Engineering");
        var task = await ReadAsync<TaskResult>(await CreateTaskAsync(alex, workspace.Id, mobile.Id, new { title = "Private work", assigneeId = omidId }));

        (await alex.DeleteAsync($"/api/workspaces/{workspace.Id}/teams/{engineering.Id}/members/{omidId}")).EnsureSuccessStatusCode();
        await ReadAsync<CommentResult>(await alex.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{task.Id}/comments", new { body = "Secret roadmap details" }));

        (await Factory.DbAsync(db => db.Notifications.CountAsync(n => n.UserId == omidId && n.TaskId == task.Id && n.Type == Domain.Enums.NotificationType.CommentAdded)))
            .Should().Be(0);
    }
}

public sealed record UnreadCount(int Count);
