using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace TaskFlow.IntegrationTests.Infrastructure;

/// <summary>
/// Gives every test its own API instance and database seeded with the demo workspace:
/// Northwind Studio with Alex (owner, system admin), Sara (admin), David and Lina (members) and
/// Omid (viewer); projects WEB (visible to the workspace) and MOB (private, shared with Engineering).
/// </summary>
[Collection(PostgresCollection.Name)]
public abstract class IntegrationTestBase : IAsyncLifetime
{
    public const string Sara = "sara@taskflow.local";
    public const string David = "david@taskflow.local";
    public const string Lina = "lina@taskflow.local";
    public const string Omid = "omid@taskflow.local";

    protected static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresFixture _postgres;
    private ApiFactory? _factory;

    protected IntegrationTestBase(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    protected ApiFactory Factory => _factory ?? throw new InvalidOperationException("PostgreSQL is not available.");

    protected PostgresFixture Postgres => _postgres;

    protected virtual IReadOnlyDictionary<string, string?>? Settings => null;

    /// <summary>
    /// Extra service registrations for one test class, applied after the application's own.
    /// </summary>
    protected virtual void ConfigureServices(IServiceCollection services)
    {
    }

    public Task InitializeAsync()
    {
        if (_postgres.IsAvailable)
            _factory = new ApiFactory(_postgres, Settings, ConfigureServices);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
            await _factory.DisposeAsync();
    }

    protected void SkipWhenPostgresIsUnavailable() => Skip.IfNot(_postgres.IsAvailable, _postgres.SkipReason);

    protected HttpClient CreateClient(string? accessToken = null)
    {
        var client = Factory.CreateClient();
        if (accessToken is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    protected async Task<AuthResult> LoginAsync(string email, string? password = null)
    {
        password ??= email == ApiFactory.AdminEmail ? ApiFactory.AdminPassword : ApiFactory.DemoPassword;
        using var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new { email, password });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<AuthResult>(Json))!;
    }

    protected async Task<HttpClient> ClientForAsync(string email) => CreateClient((await LoginAsync(email)).AccessToken);

    protected async Task<AuthResult> RegisterAsync(string? email = null, string password = "Passw0rd!")
    {
        using var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/register", new
        {
            email = email ?? $"user-{Guid.NewGuid():N}@example.com",
            password,
            displayName = "Test User"
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<AuthResult>(Json))!;
    }

    protected static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    protected static async Task<T> GetAsync<T>(HttpClient client, string url) => await ReadAsync<T>(await client.GetAsync(url));

    protected static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(body))
            return null;
        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    protected static async Task<WorkspaceResult> DemoWorkspaceAsync(HttpClient client) =>
        (await GetAsync<List<WorkspaceResult>>(client, "/api/workspaces")).Single(w => w.Slug == "northwind-studio");

    protected static async Task<ProjectResult> ProjectAsync(HttpClient client, Guid workspaceId, string key) =>
        (await GetAsync<PagedResult<ProjectResult>>(client, $"/api/workspaces/{workspaceId}/projects?pageSize=50")).Items.Single(p => p.Key == key);

    protected static Task<BoardResult> BoardAsync(HttpClient client, Guid workspaceId, Guid projectId) =>
        GetAsync<BoardResult>(client, $"/api/workspaces/{workspaceId}/projects/{projectId}/board");

    protected static Task<HttpResponseMessage> CreateTaskAsync(HttpClient client, Guid workspaceId, Guid projectId, object body, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/workspaces/{workspaceId}/projects/{projectId}/tasks")
        {
            Content = JsonContent.Create(body)
        };
        if (idempotencyKey is not null)
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        return client.SendAsync(request);
    }

    protected static Task<HttpResponseMessage> MoveAsync(HttpClient client, Guid workspaceId, CardResult card, Guid columnId, int index) =>
        client.PostAsJsonAsync($"/api/workspaces/{workspaceId}/tasks/{card.Id}/move", new { columnId, index, version = card.Version });

    protected static async Task<Guid> UserIdAsync(HttpClient client, Guid workspaceId, string email) =>
        (await GetAsync<List<MemberResult>>(client, $"/api/workspaces/{workspaceId}/members")).Single(m => m.Email == email).User.Id;
}

public sealed record AuthResult(string AccessToken, string RefreshToken, UserResult User);

public sealed record UserResult(Guid Id, string Email, string DisplayName, bool IsSystemAdmin);

public sealed record UserSummary(Guid Id, string DisplayName, string AvatarColor);

public sealed record WorkspaceResult(Guid Id, string Name, string Slug, string MyRole, List<string> MyPermissions);

public sealed record MemberResult(UserSummary User, string Email, string Role);

public sealed record PagedResult<T>(List<T> Items, int Page, int PageSize, long TotalCount, int TotalPages, bool HasPrevious, bool HasNext);

public sealed record CursorPage<T>(List<T> Items, string? NextCursor);

public sealed record ProjectResult(Guid Id, Guid WorkspaceId, string Name, string Key, string Visibility, bool IsArchived, string MyRole, int OpenTaskCount, int TotalTaskCount);

public sealed record LabelResult(Guid Id, string Name, string Color);

public sealed record CardResult(Guid Id, string Key, string Title, string Priority, DateTimeOffset? DueDate, UserSummary? Assignee,
    List<LabelResult> Labels, int ChecklistDone, int ChecklistTotal, int CommentCount, double Position, uint Version);

public sealed record ColumnResult(Guid Id, string Name, string Category, int Position, List<CardResult> Tasks);

public sealed record BoardResult(Guid ProjectId, string ProjectName, string ProjectKey, List<ColumnResult> Columns, string? MyRole);

public sealed record ChecklistItemResult(Guid Id, string Text, bool IsDone, int Position);

public sealed record TaskResult(Guid Id, Guid ProjectId, string Key, int Number, string Title, string? Description, string Priority,
    DateTimeOffset? DueDate, Guid ColumnId, string ColumnName, string ColumnCategory, UserSummary? Assignee, List<LabelResult> Labels,
    List<ChecklistItemResult> Checklist, int CommentCount, DateTimeOffset? CompletedAt, uint Version);

public sealed record TaskSummaryResult(Guid Id, Guid ProjectId, string Key, string Title, string Priority, DateTimeOffset? DueDate,
    string ColumnName, string ColumnCategory, UserSummary? Assignee, uint Version);

public sealed record CommentResult(Guid Id, Guid TaskId, UserSummary? Author, string Body, DateTimeOffset CreatedAt);

public sealed record NotificationResult(Guid Id, string Type, string Title, string? Body, Guid? TaskId, bool IsRead, DateTimeOffset CreatedAt);

public sealed record ActivityResult(Guid Id, string Type, UserSummary? Actor, Guid? TaskId, Dictionary<string, string?> Data);

public sealed record AuditLogResult(Guid Id, string EntityType, Guid EntityId, string Action, Guid? UserId, JsonElement Changes);

public sealed record InvitationResult(Guid Id, string Email, string Role, string Status, string? Token);
