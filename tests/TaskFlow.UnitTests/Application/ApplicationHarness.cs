using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using TaskFlow.Application;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Caching;
using TaskFlow.Application.Common;
using TaskFlow.Domain.Entities;
using TaskFlow.Domain.Enums;
using TaskFlow.Infrastructure.Caching;
using TaskFlow.Infrastructure.Identity;
using TaskFlow.Infrastructure.Persistence;

namespace TaskFlow.UnitTests.Application;

/// <summary>
/// The application layer wired as in production, on the EF Core in-memory provider. Paths that need
/// PostgreSQL (bulk updates, task numbering) are covered by the integration tests.
/// </summary>
public sealed class ApplicationHarness : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    public ApplicationHarness()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SigningKey"] = "unit-test-signing-key-0123456789abcdef"
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<TimeProvider>(Clock);
        new ApplicationStartup().ConfigureServices(services, configuration);

        var databaseName = Guid.NewGuid().ToString("N");
        services.AddDbContext<AppDbContext>(options => options
            .UseInMemoryDatabase(databaseName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddSingleton<ICacheBase>(new MemoryCacheBase(Options.Create(new CacheOptions())));
        services.AddSingleton<ICurrentUser>(CurrentUser);
        services.AddSingleton(Realtime);
        services.AddSingleton(Substitute.For<IEmailSender>());
        services.AddSingleton<IPasswordHasher>(new BCryptPasswordHasher(4));
        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        services.AddSingleton<ITokenService, JwtTokenService>();

        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero));

    public TestCurrentUser CurrentUser { get; } = new();

    public IRealtimeNotifier Realtime { get; } = Substitute.For<IRealtimeNotifier>();

    /// <summary>
    /// Runs <paramref name="work"/> in a fresh scope, like one HTTP request, signed in as <paramref name="user"/>.
    /// </summary>
    public async Task<T> AsAsync<T>(User? user, Func<IServiceProvider, Task<T>> work)
    {
        CurrentUser.UserId = user?.Id;
        await using var scope = _provider.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    public Task AsAsync(User? user, Func<IServiceProvider, Task> work) =>
        AsAsync<object?>(user, async sp => { await work(sp); return null; });

    public async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public Task DbAsync(Func<AppDbContext, Task> work) => DbAsync<object?>(async db => { await work(db); return null; });

    public async Task<User> AddUserAsync(string name)
    {
        var user = new User($"{name.ToLowerInvariant()}@example.com", name, "hash");
        await DbAsync(async db => { db.Users.Add(user); await db.SaveChangesAsync(); });
        return user;
    }

    public async Task<Workspace> AddWorkspaceAsync(User owner, params (User User, WorkspaceRole Role)[] members)
    {
        var workspace = new Workspace("Acme", $"acme-{Guid.NewGuid():N}"[..20], owner.Id);
        await DbAsync(async db =>
        {
            db.Workspaces.Add(workspace);
            db.WorkspaceMembers.Add(new WorkspaceMember(workspace.Id, owner.Id, WorkspaceRole.Owner, Clock.GetUtcNow()));
            foreach (var (user, role) in members)
                db.WorkspaceMembers.Add(new WorkspaceMember(workspace.Id, user.Id, role, Clock.GetUtcNow()));
            await db.SaveChangesAsync();
        });
        return workspace;
    }

    public async Task<(Project Project, List<BoardColumn> Columns)> AddProjectAsync(Workspace workspace, string key, ProjectVisibility visibility, User creator)
    {
        var project = new Project(workspace.Id, $"Project {key}", key, null, "#6366F1", visibility, creator.Id);
        var columns = BoardColumn.Defaults(workspace.Id, project.Id).ToList();
        await DbAsync(async db =>
        {
            db.Projects.Add(project);
            db.BoardColumns.AddRange(columns);
            await db.SaveChangesAsync();
        });
        return (project, columns);
    }

    public async Task<TaskItem> AddTaskAsync(Project project, BoardColumn column, int number, string title,
        TaskPriority priority = TaskPriority.Medium, User? assignee = null, DateTimeOffset? dueDate = null)
    {
        var task = new TaskItem(project.WorkspaceId, project.Id, column.Id, number, title, null, priority, dueDate, project.CreatedById, number * 1024d);
        if (assignee is not null)
            task.AssignTo(assignee.Id, project.CreatedById);
        task.SyncCompletion(column.Category, Clock.GetUtcNow());
        await DbAsync(async db => { db.Tasks.Add(task); await db.SaveChangesAsync(); });
        return task;
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}

public sealed class TestCurrentUser : ICurrentUser
{
    public Guid? UserId { get; set; }

    public bool IsSystemAdmin { get; set; }

    public string? IpAddress => "127.0.0.1";

    public string? CorrelationId => "unit-test";
}
