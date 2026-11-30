using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using TaskFlow.IntegrationTests.Infrastructure;

namespace TaskFlow.IntegrationTests;

public sealed class PlatformTests : IntegrationTestBase
{
    public PlatformTests(PostgresFixture postgres) : base(postgres)
    {
    }

    [SkippableFact]
    public async Task Health_endpoints_report_the_dependencies()
    {
        SkipWhenPostgresIsUnavailable();
        using var client = CreateClient();

        var live = await client.GetAsync("/health/live");
        var ready = await client.GetAsync("/health/ready");

        live.StatusCode.Should().Be(HttpStatusCode.OK);
        ready.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await ready.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("status").GetString().Should().Be("Healthy");
        body.RootElement.GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("name").GetString()).Should().Contain("postgres");
    }

    [SkippableFact]
    public async Task Validation_errors_use_problem_details_with_field_errors()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");

        var response = await CreateTaskAsync(sara, workspace.Id, web.Id, new { title = new string('x', 300) });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("code").GetString().Should().Be("validation_failed");
        body.RootElement.GetProperty("errors").TryGetProperty("Title", out _).Should().BeTrue();
        body.RootElement.TryGetProperty("traceId", out _).Should().BeTrue();
    }

    [SkippableFact]
    public async Task Malformed_json_gets_the_same_problem_shape()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");

        var response = await sara.PostAsync($"/api/workspaces/{workspace.Id}/projects/{web.Id}/tasks",
            new StringContent("{\"title\": ", Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(response)).Should().Be("validation_failed");
    }

    [SkippableFact]
    public async Task Unknown_enum_values_are_rejected()
    {
        SkipWhenPostgresIsUnavailable();
        using var sara = await ClientForAsync(Sara);
        var workspace = await DemoWorkspaceAsync(sara);
        var web = await ProjectAsync(sara, workspace.Id, "WEB");

        var response = await CreateTaskAsync(sara, workspace.Id, web.Id, new { title = "x", priority = "Whenever" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [SkippableFact]
    public async Task Anonymous_calls_get_a_401_problem()
    {
        SkipWhenPostgresIsUnavailable();
        using var client = CreateClient();

        var response = await client.GetAsync("/api/workspaces");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ProblemCodeAsync(response)).Should().Be("unauthorized");
    }

    [SkippableFact]
    public async Task Every_response_carries_a_correlation_id()
    {
        SkipWhenPostgresIsUnavailable();
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add("X-Correlation-Id", "test-correlation-123");

        var response = await client.SendAsync(request);
        var generated = await client.GetAsync("/health/live");

        response.Headers.GetValues("X-Correlation-Id").Should().Equal("test-correlation-123");
        generated.Headers.GetValues("X-Correlation-Id").Single().Should().NotBeNullOrWhiteSpace();
    }

    [SkippableFact]
    public async Task Swagger_documents_the_api()
    {
        SkipWhenPostgresIsUnavailable();
        using var client = CreateClient();

        var response = await client.GetAsync("/swagger/v1/swagger.json");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await response.Content.ReadAsStringAsync();
        json.Should().Contain("/api/workspaces/{workspaceId}/projects/{projectId}/tasks").And.Contain("Idempotency-Key").And.Contain("bearer");
    }

    [SkippableFact]
    public async Task The_demo_client_is_served_from_the_root()
    {
        SkipWhenPostgresIsUnavailable();
        using var client = CreateClient();

        var page = await client.GetStringAsync("/");

        page.Should().Contain("TaskFlow").And.Contain("signalr.min.js");
    }
}

public sealed class RateLimitTests : IntegrationTestBase
{
    public RateLimitTests(PostgresFixture postgres) : base(postgres)
    {
    }

    protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["RateLimiting:AuthPermitLimit"] = "3"
    };

    [SkippableFact]
    public async Task Sign_in_attempts_are_rate_limited()
    {
        SkipWhenPostgresIsUnavailable();
        using var client = CreateClient();

        var responses = new List<HttpResponseMessage>();
        for (var i = 0; i < 5; i++)
            responses.Add(await client.PostAsJsonAsync("/api/auth/login", new { email = "x@example.com", password = "whatever1" }));

        responses.Take(3).Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Unauthorized);
        responses.Last().StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await ProblemCodeAsync(responses.Last())).Should().Be("rate_limited");
    }
}
