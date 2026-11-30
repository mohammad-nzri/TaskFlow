using System.Net;
using Microsoft.EntityFrameworkCore;
using TaskFlow.IntegrationTests.Infrastructure;

namespace TaskFlow.IntegrationTests;

public sealed class IdempotencyTests : IntegrationTestBase
{
    public IdempotencyTests(PostgresFixture postgres) : base(postgres)
    {
    }

    [SkippableFact]
    public async Task A_retried_request_returns_the_original_task()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var body = new { title = "Retry me", priority = "High" };

        var first = await CreateTaskAsync(david, workspace.Id, web.Id, body, "retry-1");
        var second = await CreateTaskAsync(david, workspace.Id, web.Id, body, "retry-1");

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        second.Headers.GetValues("Idempotent-Replayed").Should().Equal("true");
        (await ReadAsync<TaskResult>(second)).Id.Should().Be((await ReadAsync<TaskResult>(first)).Id);
    }

    [SkippableFact]
    public async Task Parallel_duplicates_create_exactly_one_task()
    {
        SkipWhenPostgresIsUnavailable();
        var token = (await LoginAsync(David)).AccessToken;
        using var david = CreateClient(token);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var title = $"Parallel {Guid.NewGuid():N}";

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var client = CreateClient(token);
            return await CreateTaskAsync(client, workspace.Id, web.Id, new { title }, "parallel-key");
        }));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Created || r.StatusCode == HttpStatusCode.OK);
        responses.Count(r => r.StatusCode == HttpStatusCode.Created).Should().Be(1);
        var ids = await Task.WhenAll(responses.Select(r => ReadAsync<TaskResult>(r)));
        ids.Select(t => t.Id).Distinct().Should().ContainSingle();
        (await Factory.DbAsync(db => db.Tasks.CountAsync(t => t.Title == title))).Should().Be(1);
    }

    [SkippableFact]
    public async Task Reusing_a_key_with_a_different_body_is_rejected()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");

        await CreateTaskAsync(david, workspace.Id, web.Id, new { title = "Original" }, "same-key");
        var response = await CreateTaskAsync(david, workspace.Id, web.Id, new { title = "Different" }, "same-key");

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ProblemCodeAsync(response)).Should().Be("idempotency_key_reused");
    }

    [SkippableFact]
    public async Task Keys_are_scoped_to_the_caller()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        using var lina = await ClientForAsync(Lina);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");
        var body = new { title = "Shared key" };

        var first = await CreateTaskAsync(david, workspace.Id, web.Id, body, "shared");
        var second = await CreateTaskAsync(lina, workspace.Id, web.Id, body, "shared");

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Created);
        (await ReadAsync<TaskResult>(second)).Id.Should().NotBe((await ReadAsync<TaskResult>(first)).Id);
    }

    [SkippableFact]
    public async Task A_failed_request_does_not_burn_the_key()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");

        var failed = await CreateTaskAsync(david, workspace.Id, web.Id, new { title = "Bad column", columnId = Guid.NewGuid() }, "after-failure");
        var fixedRequest = await CreateTaskAsync(david, workspace.Id, web.Id, new { title = "Bad column", columnId = (Guid?)null }, "after-failure");

        failed.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        fixedRequest.StatusCode.Should().Be(HttpStatusCode.Created, await fixedRequest.Content.ReadAsStringAsync());
    }

    [SkippableFact]
    public async Task Malformed_keys_are_rejected()
    {
        SkipWhenPostgresIsUnavailable();
        using var david = await ClientForAsync(David);
        var workspace = await DemoWorkspaceAsync(david);
        var web = await ProjectAsync(david, workspace.Id, "WEB");

        var response = await CreateTaskAsync(david, workspace.Id, web.Id, new { title = "x" }, new string('k', 150));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
