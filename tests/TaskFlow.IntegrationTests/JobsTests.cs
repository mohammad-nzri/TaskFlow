using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaskFlow.Application.Jobs;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.IntegrationTests.Infrastructure;

namespace TaskFlow.IntegrationTests;

public sealed class JobsTests : IntegrationTestBase
{
    public JobsTests(PostgresFixture postgres) : base(postgres)
    {
    }

    private async Task<T> RunAsync<T>(Func<IServiceProvider, Task<T>> job)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await job(scope.ServiceProvider);
    }

    [SkippableFact]
    public async Task Due_date_reminders_go_out_once()
    {
        SkipWhenPostgresIsUnavailable();
        using var _ = await ClientForAsync(Sara);

        var first = await RunAsync(sp => sp.GetRequiredService<DueDateReminderJob>().RunAsync());
        var second = await RunAsync(sp => sp.GetRequiredService<DueDateReminderJob>().RunAsync());

        first.Should().BeGreaterThan(0);
        second.Should().Be(0);
        var stored = await Factory.DbAsync(db => db.Notifications.CountAsync(n => n.Type == NotificationType.TaskDueSoon));
        stored.Should().Be(first);
    }

    [SkippableFact]
    public async Task A_reminder_run_that_fails_to_save_leaves_the_tasks_unmarked()
    {
        SkipWhenPostgresIsUnavailable();
        using var _ = await ClientForAsync(Sara);

        await Factory.DbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION fail_notification_insert() RETURNS trigger LANGUAGE plpgsql AS
                $$ BEGIN RAISE EXCEPTION 'simulated failure'; END $$;
                CREATE TRIGGER fail_notification_insert BEFORE INSERT ON notifications
                FOR EACH ROW EXECUTE FUNCTION fail_notification_insert();
                """);
            return 0;
        });

        var failed = () => RunAsync(sp => sp.GetRequiredService<DueDateReminderJob>().RunAsync());
        await failed.Should().ThrowAsync<Exception>();

        await Factory.DbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_notification_insert ON notifications; DROP FUNCTION fail_notification_insert();");
            return 0;
        });

        var retried = await RunAsync(sp => sp.GetRequiredService<DueDateReminderJob>().RunAsync());

        retried.Should().BeGreaterThan(0, "reminders that were never stored must go out on the next run");
        (await Factory.DbAsync(db => db.Notifications.CountAsync(n => n.Type == NotificationType.TaskDueSoon))).Should().Be(retried);
    }

    [SkippableFact]
    public async Task Parallel_reminder_runs_do_not_send_duplicates()
    {
        SkipWhenPostgresIsUnavailable();
        using var _ = await ClientForAsync(Sara);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RunAsync(sp => sp.GetRequiredService<DueDateReminderJob>().RunAsync())));

        var stored = await Factory.DbAsync(db => db.Notifications
            .Where(n => n.Type == NotificationType.TaskDueSoon)
            .GroupBy(n => n.TaskId)
            .Select(g => g.Count())
            .ToListAsync());
        stored.Should().OnlyContain(count => count == 1);
        results.Sum().Should().Be(stored.Count);
    }

    [SkippableFact]
    public async Task Changing_the_due_date_allows_a_new_reminder()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");
        var davidId = await UserIdAsync(sara, workspace.Id, David);
        var task = await ReadAsync<TaskResult>(await CreateTaskAsync(sara, workspace.Id, web.Id,
            new { title = "Due tomorrow", assigneeId = davidId, dueDate = DateTimeOffset.UtcNow.AddHours(12) }));

        await RunAsync(sp => sp.GetRequiredService<DueDateReminderJob>().RunAsync());
        var current = await GetAsync<TaskResult>(sara, $"/api/workspaces/{workspace.Id}/tasks/{task.Id}");
        await ReadAsync<TaskResult>(await sara.PutAsJsonAsync($"/api/workspaces/{workspace.Id}/tasks/{task.Id}",
            new { title = current.Title, priority = current.Priority, dueDate = DateTimeOffset.UtcNow.AddHours(20), version = current.Version }));
        await RunAsync(sp => sp.GetRequiredService<DueDateReminderJob>().RunAsync());

        (await Factory.DbAsync(db => db.Notifications.CountAsync(n => n.TaskId == task.Id && n.Type == NotificationType.TaskDueSoon))).Should().Be(2);
    }

    [SkippableFact]
    public async Task Reminders_skip_assignees_who_can_no_longer_see_the_project()
    {
        SkipWhenPostgresIsUnavailable();
        using var alex = await ClientForAsync(ApiFactory.AdminEmail);
        var workspace = await DemoWorkspaceAsync(alex);
        var mobile = await ProjectAsync(alex, workspace.Id, "MOB");
        var omidId = await UserIdAsync(alex, workspace.Id, Omid);
        var engineering = (await GetAsync<List<TeamResult>>(alex, $"/api/workspaces/{workspace.Id}/teams")).Single(t => t.Name == "Engineering");
        var task = await ReadAsync<TaskResult>(await CreateTaskAsync(alex, workspace.Id, mobile.Id,
            new { title = "Due soon, private", assigneeId = omidId, dueDate = DateTimeOffset.UtcNow.AddHours(6) }));

        (await alex.DeleteAsync($"/api/workspaces/{workspace.Id}/teams/{engineering.Id}/members/{omidId}")).EnsureSuccessStatusCode();
        await RunAsync(sp => sp.GetRequiredService<DueDateReminderJob>().RunAsync());

        (await Factory.DbAsync(db => db.Notifications.CountAsync(n => n.TaskId == task.Id && n.Type == NotificationType.TaskDueSoon))).Should().Be(0);
    }

    [SkippableFact]
    public async Task The_daily_digest_runs_once_per_day()
    {
        SkipWhenPostgresIsUnavailable();
        using var _ = await ClientForAsync(Sara);

        var first = await RunAsync(sp => sp.GetRequiredService<DailyDigestJob>().RunAsync());
        var second = await RunAsync(sp => sp.GetRequiredService<DailyDigestJob>().RunAsync());

        first.Should().BeGreaterThan(0);
        second.Should().Be(0);
    }

    [SkippableFact]
    public async Task Parallel_daily_digest_runs_send_one_digest_per_user_and_workspace()
    {
        SkipWhenPostgresIsUnavailable();
        using var _ = await ClientForAsync(Sara);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RunAsync(sp => sp.GetRequiredService<DailyDigestJob>().RunAsync())));

        var counts = await Factory.DbAsync(db => db.Notifications
            .Where(n => n.Type == NotificationType.DailyDigest)
            .GroupBy(n => new { n.UserId, n.WorkspaceId })
            .Select(g => g.Count())
            .ToListAsync());
        counts.Should().NotBeEmpty().And.OnlyContain(count => count == 1);
        results.Sum().Should().Be(counts.Count);
    }

    [SkippableFact]
    public async Task Cleanup_removes_expired_idempotency_records_and_old_read_notifications()
    {
        SkipWhenPostgresIsUnavailable();
        var david = await LoginAsync(David);
        var old = DateTimeOffset.UtcNow.AddDays(-90);
        await Factory.DbAsync(async db =>
        {
            db.IdempotencyRecords.Add(new IdempotencyRecord(david.User.Id, "task.create", "old-key", "hash", old));
            var notification = new Notification(david.User.Id, null, NotificationType.DailyDigest, "Old digest", null, old);
            notification.MarkRead(old);
            db.Notifications.Add(notification);
            return await db.SaveChangesAsync();
        });

        await RunAsync(sp => sp.GetRequiredService<CleanupJob>().RunAsync());

        (await Factory.DbAsync(db => db.IdempotencyRecords.CountAsync(r => r.Key == "old-key"))).Should().Be(0);
        (await Factory.DbAsync(db => db.Notifications.CountAsync(n => n.Title == "Old digest"))).Should().Be(0);
    }
}

public sealed class JobsDashboardTests : IntegrationTestBase
{
    public JobsDashboardTests(PostgresFixture postgres) : base(postgres)
    {
    }

    protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["Hangfire:Enabled"] = "true",
        ["Hangfire:ServerEnabled"] = "false"
    };

    [SkippableFact]
    public async Task The_dashboard_is_only_for_system_admins()
    {
        SkipWhenPostgresIsUnavailable();
        var admin = await LoginAsync(ApiFactory.AdminEmail);
        var sara = await LoginAsync(Sara);

        using var anonymous = Factory.CreateClient(new() { HandleCookies = false });
        (await anonymous.GetAsync("/hangfire")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var bearerOnly = Factory.CreateClient(new() { HandleCookies = false });
        bearerOnly.DefaultRequestHeaders.Authorization = new("Bearer", sara.AccessToken);
        (await bearerOnly.GetAsync("/hangfire")).StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);

        // The cookie is Secure outside Development, so the browser has to talk https to send it back.
        using var browser = Factory.CreateClient(new() { HandleCookies = true, BaseAddress = new Uri("https://localhost") });
        browser.DefaultRequestHeaders.Authorization = new("Bearer", admin.AccessToken);
        var session = await browser.PostAsync("/api/auth/jobs-dashboard-session", null);
        session.StatusCode.Should().Be(HttpStatusCode.NoContent);
        session.Headers.GetValues("Set-Cookie").Single().Should().Contain("httponly").And.Contain("samesite=strict").And.Contain("path=/hangfire");

        browser.DefaultRequestHeaders.Authorization = null;
        (await browser.GetAsync("/hangfire")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [SkippableFact]
    public async Task The_dashboard_cookie_is_not_accepted_by_the_api()
    {
        SkipWhenPostgresIsUnavailable();
        var admin = await LoginAsync(ApiFactory.AdminEmail);
        using var client = Factory.CreateClient(new() { HandleCookies = false });
        client.DefaultRequestHeaders.Add("Cookie", $"tf_jobs={admin.AccessToken}");

        (await client.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
