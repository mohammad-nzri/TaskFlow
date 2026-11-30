using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TaskFlow.IntegrationTests.Infrastructure;

namespace TaskFlow.IntegrationTests;

public sealed class AuditTests : IntegrationTestBase
{
    public AuditTests(PostgresFixture postgres) : base(postgres)
    {
    }

    [SkippableFact]
    public async Task Updates_record_old_and_new_values_with_the_actor()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        var card = (await BoardAsync(sara, workspace.Id, web.Id)).Columns[0].Tasks[0];
        var saraId = await UserIdAsync(sara, workspace.Id, Sara);

        await ReadAsync<TaskResult>(await sara.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{card.Id}",
            new { title = "Audited title", priority = card.Priority, version = card.Version }));

        var logs = await GetAsync<PagedResult<AuditLogResult>>(sara, $"/api/workspaces/{workspace.Id}/audit-logs?entityId={card.Id}&action=Updated");
        var entry = logs.Items.Should().ContainSingle().Subject;

        entry.UserId.Should().Be(saraId);
        entry.EntityType.Should().Be("TaskItem");
        entry.Changes.GetProperty("Title").GetProperty("old").GetString().Should().Be(card.Title);
        entry.Changes.GetProperty("Title").GetProperty("new").GetString().Should().Be("Audited title");
        entry.Changes.TryGetProperty("UpdatedAt", out _).Should().BeFalse("bookkeeping columns are noise");
    }

    [SkippableFact]
    public async Task Deletes_keep_the_last_known_values()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        var task = await ReadAsync<TaskResult>(await CreateTaskAsync(sara, workspace.Id, web.Id, new { title = "To be deleted" }));

        (await sara.DeleteAsync($"/api/workspaces/{workspace.Id}/tasks/{task.Id}")).EnsureSuccessStatusCode();

        var logs = await GetAsync<PagedResult<AuditLogResult>>(sara, $"/api/workspaces/{workspace.Id}/audit-logs?entityId={task.Id}&action=Deleted");
        logs.Items.Should().ContainSingle().Which.Changes.GetProperty("Title").GetProperty("old").GetString().Should().Be("To be deleted");
    }

    [SkippableFact]
    public async Task Secrets_are_never_written_to_the_audit_log()
    {
        SkipWhenPostgresIsUnavailable();
        using var lina = await ClientForAsync(Lina);
        (await lina.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = ApiFactory.DemoPassword, newPassword = "An0ther-Passw0rd!" }))
            .EnsureSuccessStatusCode();

        var entries = await Factory.DbAsync(db => db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "User" || a.EntityType == "RefreshToken")
            .Select(a => a.Changes)
            .ToListAsync());

        entries.Should().NotBeEmpty();
        entries.Should().OnlyContain(c => !c.Contains("$2", StringComparison.Ordinal), "no bcrypt hash may leak");
        entries.Should().Contain(c => c.Contains("PasswordHash", StringComparison.Ordinal), "the password change itself is audited");
        entries.Where(c => c.Contains("PasswordHash", StringComparison.Ordinal)).Should().OnlyContain(c => c.Contains("***", StringComparison.Ordinal));
        entries.Should().NotContain(c => c.Contains("TokenHash", StringComparison.Ordinal) && !c.Contains("***", StringComparison.Ordinal));
    }

    [SkippableFact]
    public async Task Audit_entries_are_scoped_to_their_workspace()
    {
        SkipWhenPostgresIsUnavailable();
        var stranger = await RegisterAsync();
        using var client = CreateClient(stranger.AccessToken);
        var own = await ReadAsync<WorkspaceResult>(await client.PostAsJsonAsync("/api/workspaces", new { name = "Private Co" }));

        var logs = await GetAsync<PagedResult<AuditLogResult>>(client, $"/api/workspaces/{own.Id}/audit-logs?pageSize=100");

        logs.Items.Should().NotBeEmpty();
        logs.Items.Should().OnlyContain(l => l.EntityType == "Workspace" || l.EntityType == "WorkspaceMember");
    }
}
