using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using StackExchange.Redis;
using TaskFlow.Infrastructure.Persistence;

namespace TaskFlow.IntegrationTests.Infrastructure;

/// <summary>
/// Hosts the real application against a database that only this factory uses. The database is
/// created on first start (migrations + demo seed) and dropped on dispose.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public const string AdminEmail = "admin@taskflow.local";
    public const string AdminPassword = "Admin123!";
    public const string DemoPassword = "Demo123!";

    private readonly PostgresFixture _postgres;
    private readonly IReadOnlyDictionary<string, string?> _overrides;
    private readonly Action<IServiceCollection>? _configureServices;
    private readonly string _environment;

    public ApiFactory(PostgresFixture postgres, IReadOnlyDictionary<string, string?>? overrides = null,
        Action<IServiceCollection>? configureServices = null, string environment = "Testing")
    {
        _postgres = postgres;
        _environment = environment;
        _overrides = overrides ?? new Dictionary<string, string?>();
        _configureServices = configureServices;
        DatabaseName = postgres.CreateDatabaseName();
    }

    public string DatabaseName { get; }

    public string ConnectionString => _postgres.ConnectionStringFor(DatabaseName);

    /// <summary>
    /// A context on the test database, for assertions on what was actually stored.
    /// </summary>
    public AsyncServiceScope CreateScope() => Services.CreateAsyncScope();

    public async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);

        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = ConnectionString,
            ["ConnectionStrings:Redis"] = _postgres.RedisConnectionString ?? string.Empty,
            ["Redis:InstanceName"] = $"{DatabaseName}:",
            ["Jwt:SigningKey"] = "integration-tests-signing-key-0123456789abcdef",
            ["Hangfire:Enabled"] = "false",
            ["Security:PasswordWorkFactor"] = "4",
            ["Seed:SampleData"] = "true",
            ["Seed:AdminEmail"] = AdminEmail,
            ["Seed:AdminPassword"] = AdminPassword,
            ["Seed:DemoPassword"] = DemoPassword,
            ["RateLimiting:AuthPermitLimit"] = "10000",
            ["RateLimiting:ApiTokensPerMinute"] = "100000",
            ["Swagger:Enabled"] = "true",
            ["Serilog:MinimumLevel:Default"] = "Warning",
            ["Serilog:WriteTo:1:Args:path"] = Path.Combine(Path.GetTempPath(), "taskflow-tests", "log-.log")
        };

        foreach (var (key, value) in _overrides)
            settings[key] = value;

        foreach (var (key, value) in settings)
            builder.UseSetting(key, value);

        builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(settings));

        if (_configureServices is not null)
            builder.ConfigureServices(_configureServices);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await using (var connection = new NpgsqlConnection(ConnectionString))
            NpgsqlConnection.ClearPool(connection);
        try
        {
            await _postgres.DropDatabaseAsync(DatabaseName);
        }
        catch (NpgsqlException)
        {
            // PostgresFixture removes anything left over at the end of the run.
        }

        await RemoveRedisKeysAsync();
    }

    private async Task RemoveRedisKeysAsync()
    {
        if (_postgres.RedisConnectionString is null)
            return;

        try
        {
            await using var redis = await ConnectionMultiplexer.ConnectAsync(_postgres.RedisConnectionString);
            var database = redis.GetDatabase();
            foreach (var server in redis.GetServers())
            {
                var keys = server.Keys(pattern: $"{DatabaseName}:*", pageSize: 500).ToArray();
                if (keys.Length > 0)
                    await database.KeyDeleteAsync(keys);
            }
        }
        catch (RedisException)
        {
            // The keys expire on their own; cleaning up is a courtesy.
        }
    }
}
