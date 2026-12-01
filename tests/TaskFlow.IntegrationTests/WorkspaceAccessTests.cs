using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TaskFlow.IntegrationTests.Infrastructure;

namespace TaskFlow.IntegrationTests;

public sealed class WorkspaceAccessTests : IntegrationTestBase
{
    public WorkspaceAccessTests(PostgresFixture postgres) : base(postgres)
    {
    }

    [SkippableFact]
    public async Task Members_see_their_role_and_permissions()
    {
        SkipWhenPostgresIsUnavailable();
        using var viewer = await ClientForAsync(Omid);

        var workspace = await DemoWorkspaceAsync(viewer);

        workspace.MyRole.Should().Be("Viewer");
        workspace.MyPermissions.Should().Equal("workspace.read");
    }

    [SkippableFact]
    public async Task Outsiders_cannot_tell_a_workspace_exists()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        using var outsider = CreateClient((await RegisterAsync()).AccessToken);

        var existing = await outsider.GetAsync($"/api/workspaces/{workspace.Id}/projects");
        var missing = await outsider.GetAsync($"/api/workspaces/{Guid.NewGuid()}/projects");

        existing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ProblemCodeAsync(existing)).Should().Be(await ProblemCodeAsync(missing));
    }

    [SkippableFact]
    public async Task Viewers_are_read_only()
    {
        SkipWhenPostgresIsUnavailable();
        using var viewer = await ClientForAsync(Omid);
        var workspace = await DemoWorkspaceAsync(viewer);
        var web = await ProjectAsync(viewer, workspace.Id, "WEB");
        var board = await BoardAsync(viewer, workspace.Id, web.Id);
        var card = board.Columns[0].Tasks[0];

        (await CreateTaskAsync(viewer, workspace.Id, web.Id, new { title = "Nope" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await MoveAsync(viewer, workspace.Id, card, board.Columns[1].Id, 0)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{card.Id}/comments", new { body = "hi" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/projects", new { name = "X", key = "XX" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.GetAsync($"/api/workspaces/{workspace.Id}/audit-logs")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        board.MyRole.Should().Be("Viewer");
    }

    [SkippableFact]
    public async Task Members_cannot_manage_people_or_labels()
    {
        SkipWhenPostgresIsUnavailable();
        using var member = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(member);
        var lina = await UserIdAsync(member, workspace.Id, Lina);

        (await member.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/invitations", new { email = "x@example.com", role = "Member" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await member.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/members/{lina}", new { role = "Viewer" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await member.DeleteAsync($"/api/workspaces/{workspace.Id}/members/{lina}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await member.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/labels", new { name = "New", color = "#112233" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await member.DeleteAsync($"/api/workspaces/{workspace.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [SkippableFact]
    public async Task Admins_cannot_delete_the_workspace_or_touch_owners()
    {
        SkipWhenPostgresIsUnavailable();
        using var admin = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(admin);
        var owner = await UserIdAsync(admin, workspace.Id, ApiFactory.AdminEmail);

        (await admin.DeleteAsync($"/api/workspaces/{workspace.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/members/{owner}", new { role = "Member" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.DeleteAsync($"/api/workspaces/{workspace.Id}/members/{owner}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [SkippableFact]
    public async Task Private_projects_are_invisible_without_a_grant()
    {
        SkipWhenPostgresIsUnavailable();
        using var lina = await ClientForAsync(Lina);
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(lina);
        var mobile = await ProjectAsync(david, workspace.Id, "MOB");
        var mobileTask = (await BoardAsync(david, workspace.Id, mobile.Id)).Columns.SelectMany(c => c.Tasks).First();

        var projects = await GetAsync<PagedResult<ProjectResult>>(lina, $"/api/workspaces/{workspace.Id}/projects");
        var search = await GetAsync<PagedResult<TaskSummaryResult>>(lina, $"/api/workspaces/{workspace.Id}/tasks?pageSize=100");

        projects.Items.Should().NotContain(p => p.Key == "MOB");
        search.Items.Should().NotContain(t => t.ProjectId == mobile.Id);
        (await lina.GetAsync($"/api/workspaces/{workspace.Id}/projects/{mobile.Id}/board")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await lina.GetAsync($"/api/workspaces/{workspace.Id}/tasks/{mobileTask.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await lina.GetAsync($"/api/workspaces/{workspace.Id}/tasks/{mobileTask.Id}/comments")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [SkippableFact]
    public async Task Team_grants_give_access_to_private_projects()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);

        var mobile = await ProjectAsync(david, workspace.Id, "MOB");

        mobile.MyRole.Should().Be("Editor");
        (await CreateTaskAsync(david, workspace.Id, mobile.Id, new { title = "From the engineering team" })).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [SkippableFact]
    public async Task Granting_a_team_takes_effect_immediately()
    {
        SkipWhenPostgresIsUnavailable();
        using var admin = await ClientForAsync(Sara);
        using var lina = await ClientForAsync(Lina);
        var workspace = await DemoWorkspaceAsync(admin);
        var mobile = await ProjectAsync(admin, workspace.Id, "MOB");
        var teams = await GetAsync<List<TeamResult>>(admin, $"/api/workspaces/{workspace.Id}/teams");
        var design = teams.Single(t => t.Name == "Design");

        (await lina.GetAsync($"/api/workspaces/{workspace.Id}/projects/{mobile.Id}/board")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await admin.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/projects/{mobile.Id}/teams/{design.Id}", new { role = "Viewer" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var board = await BoardAsync(lina, workspace.Id, mobile.Id);
        board.MyRole.Should().Be("Viewer");
    }

    [SkippableFact]
    public async Task A_demotion_applies_to_the_very_next_request()
    {
        SkipWhenPostgresIsUnavailable();
        using var admin = await ClientForAsync(Sara);
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(admin);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var davidId = await UserIdAsync(admin, workspace.Id, David);

        (await CreateTaskAsync(david, workspace.Id, web.Id, new { title = "Before" })).StatusCode.Should().Be(HttpStatusCode.Created);

        (await admin.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/members/{davidId}", new { role = "Viewer" })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await CreateTaskAsync(david, workspace.Id, web.Id, new { title = "After" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [SkippableFact]
    public async Task Removed_members_lose_access_immediately()
    {
        SkipWhenPostgresIsUnavailable();
        using var admin = await ClientForAsync(Sara);
        using var lina = await ClientForAsync(Lina);
        var workspace = await DemoWorkspaceAsync(admin);
        var linaId = await UserIdAsync(admin, workspace.Id, Lina);
        (await lina.GetAsync($"/api/workspaces/{workspace.Id}/projects")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await admin.DeleteAsync($"/api/workspaces/{workspace.Id}/members/{linaId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await lina.GetAsync($"/api/workspaces/{workspace.Id}/projects")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await GetAsync<List<WorkspaceResult>>(lina, "/api/workspaces")).Should().BeEmpty();
    }

    [SkippableFact]
    public async Task Invitations_add_the_user_with_the_invited_role()
    {
        SkipWhenPostgresIsUnavailable();
        using var admin = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(admin);
        var newcomer = await RegisterAsync("newcomer@example.com");

        var invitation = await ReadAsync<InvitationResult>(await admin.PostAsJsonAsync($"/api/workspaces/{workspace.Id}/invitations",
            new { email = "Newcomer@Example.com", role = "Member" }));
        using var client = CreateClient(newcomer.AccessToken);
        var joined = await ReadAsync<WorkspaceResult>(await client.PostAsJsonAsync("/api/invitations/accept", new { token = invitation.Token }));

        joined.Id.Should().Be(workspace.Id);
        joined.MyRole.Should().Be("Member");
        (await client.PostAsJsonAsync("/api/invitations/accept", new { token = invitation.Token })).IsSuccessStatusCode.Should().BeFalse();
    }

    [SkippableFact]
    public async Task Workspaces_are_isolated_from_each_other()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var northwind = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, northwind.Id, "WEB");
        var foreignTask = (await BoardAsync(sara, northwind.Id, web.Id)).Columns[0].Tasks[0];

        var stranger = await RegisterAsync();
        using var client = CreateClient(stranger.AccessToken);
        var own = await ReadAsync<WorkspaceResult>(await client.PostAsJsonAsync("/api/workspaces", new { name = "Other Co" }));

        // The stranger owns their workspace but must not reach another tenant's rows through it.
        (await client.GetAsync($"/api/workspaces/{own.Id}/tasks/{foreignTask.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/workspaces/{own.Id}/projects/{web.Id}/board")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync($"/api/workspaces/{own.Id}/tasks/{foreignTask.Id}/comments", new { body = "hi" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var search = await GetAsync<PagedResult<TaskSummaryResult>>(client, $"/api/workspaces/{own.Id}/tasks");
        search.TotalCount.Should().Be(0);
    }

    [SkippableFact]
    public async Task Removing_a_member_drops_their_project_and_team_grants()
    {
        SkipWhenPostgresIsUnavailable();
        using var alex = await ClientForAsync(ApiFactory.AdminEmail);
        var workspace = await DemoWorkspaceAsync(alex);
        var mobile = await ProjectAsync(alex, workspace.Id, "MOB");
        var linaId = await UserIdAsync(alex, workspace.Id, Lina);
        (await alex.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/projects/{mobile.Id}/members/{linaId}", new { role = "Viewer" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await alex.DeleteAsync($"/api/workspaces/{workspace.Id}/members/{linaId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await Factory.DbAsync(db => db.ProjectMembers.CountAsync(m => m.UserId == linaId && m.WorkspaceId == workspace.Id))).Should().Be(0);
        (await Factory.DbAsync(db => db.TeamMembers.CountAsync(m => m.UserId == linaId && m.WorkspaceId == workspace.Id))).Should().Be(0);
    }

    [SkippableFact]
    public async Task Owners_stepping_down_at_the_same_time_leave_one_owner()
    {
        SkipWhenPostgresIsUnavailable();
        using var alex = await ClientForAsync(ApiFactory.AdminEmail);
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(alex);
        var alexId = await UserIdAsync(alex, workspace.Id, ApiFactory.AdminEmail);
        var saraId = await UserIdAsync(alex, workspace.Id, Sara);
        var clients = new Dictionary<Guid, HttpClient> { [alexId] = alex, [saraId] = sara };

        for (var round = 0; round < 8; round++)
        {
            var owner = await OwnerAsync();
            var other = owner == alexId ? saraId : alexId;
            (await clients[owner].PutAsJsonAsync($"/api/workspaces/{workspace.Id}/members/{other}", new { role = "Owner" }))
                .StatusCode.Should().Be(HttpStatusCode.OK);

            var demotions = await Task.WhenAll(
                alex.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/members/{alexId}", new { role = "Admin" }),
                sara.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/members/{saraId}", new { role = "Admin" }));

            demotions.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1, "only one of the two owners may step down");
            await OwnerAsync();
        }

        var lastOwner = await OwnerAsync();
        var second = lastOwner == alexId ? saraId : alexId;
        (await clients[lastOwner].PutAsJsonAsync($"/api/workspaces/{workspace.Id}/members/{second}", new { role = "Owner" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var leaving = await Task.WhenAll(
            alex.DeleteAsync($"/api/workspaces/{workspace.Id}/members/{alexId}"),
            sara.DeleteAsync($"/api/workspaces/{workspace.Id}/members/{saraId}"));

        leaving.Count(r => r.StatusCode == HttpStatusCode.NoContent).Should().Be(1, "the last owner cannot leave");
        using var david = await ClientForAsync(David);
        var members = await GetAsync<List<MemberResult>>(david, $"/api/workspaces/{workspace.Id}/members");
        members.Count(m => m.Role == "Owner").Should().Be(1);

        async Task<Guid> OwnerAsync()
        {
            using var reader = await ClientForAsync(David);
            var current = await GetAsync<List<MemberResult>>(reader, $"/api/workspaces/{workspace.Id}/members");
            var owners = current.Where(m => m.Role == "Owner").ToList();
            owners.Should().ContainSingle("a workspace keeps exactly one owner here");
            return owners[0].User.Id;
        }
    }
}

public sealed record TeamResult(Guid Id, string Name);
