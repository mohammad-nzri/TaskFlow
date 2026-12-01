using System.Globalization;
using Npgsql;
using Testcontainers.PostgreSql;

namespace TaskFlow.IntegrationTests.Infrastructure;

/// <summary>
/// Supplies a PostgreSQL server for the tests.
/// </summary>
/// <remarks>
/// Order of preference: the <c>TASKFLOW_TEST_POSTGRES</c> environment variable (any database name in it
/// is ignored), then a throwaway container through Testcontainers. When neither is available the
/// tests are skipped, unless <c>TASKFLOW_REQUIRE_DB</c> is set (as in CI): then they fail.
/// <para>
/// Every database created during a run starts with <see cref="RunPrefix"/>. Each factory drops its own
/// database when it is disposed; whatever is left (for example after a crashed test) is dropped when
/// the run ends. Databases from earlier runs that crashed before cleanup are dropped at start-up.
/// </para>
/// </remarks>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string ConnectionStringVariable = "TASKFLOW_TEST_POSTGRES";
    public const string RedisVariable = "TASKFLOW_TEST_REDIS";
    public const string RequireVariable = "TASKFLOW_REQUIRE_DB";
    private const string Prefix = "taskflow_test_";

    private PostgreSqlContainer? _container;

    public string? ServerConnectionString { get; private set; }

    public string? SkipReason { get; private set; }

    public bool IsAvailable => ServerConnectionString is not null;

    /// <summary>
    /// Whether a missing database must fail the run instead of skipping the tests.
    /// </summary>
    public static bool IsRequired(string? value) =>
        value is not null && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));

    public void EnsureAvailable() =>
        EnsureAvailable(IsAvailable, SkipReason, IsRequired(Environment.GetEnvironmentVariable(RequireVariable)));

    public static void EnsureAvailable(bool isAvailable, string? reason, bool required)
    {
        if (isAvailable)
            return;

        if (required)
            throw new InvalidOperationException($"{RequireVariable} is set but no database is available: {reason}");

        throw new SkipException(reason ?? "PostgreSQL is not available.");
    }

    /// <summary>
    /// Optional Redis server; without it the API runs on the in-memory cache.
    /// </summary>
    public string? RedisConnectionString { get; } = Environment.GetEnvironmentVariable(RedisVariable) is { Length: > 0 } redis ? redis : null;

    public string RunPrefix { get; } = string.Create(CultureInfo.InvariantCulture,
        $"{Prefix}{DateTime.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid().ToString("N")[..6]}");

    public string CreateDatabaseName() => $"{RunPrefix}_{Guid.NewGuid().ToString("N")[..10]}";

    public string ConnectionStringFor(string database) =>
        new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = database, Pooling = true, MaxPoolSize = 50 }.ConnectionString;

    public async Task<IReadOnlyList<string>> ListDatabasesAsync(string prefix)
    {
        await using var connection = new NpgsqlConnection(ConnectionStringFor("postgres"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT datname FROM pg_database WHERE datname LIKE @prefix", connection);
        command.Parameters.AddWithValue("prefix", prefix.Replace("_", "\\_", StringComparison.Ordinal) + "%");

        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            names.Add(reader.GetString(0));
        return names;
    }

    public async Task DropDatabaseAsync(string name)
    {
        await using var connection = new NpgsqlConnection(ConnectionStringFor("postgres"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\" WITH (FORCE)", connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task InitializeAsync()
    {
        var configured = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            ServerConnectionString = configured;
        }
        else
        {
            try
            {
                _container = new PostgreSqlBuilder("postgres:16-alpine").Build();
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                await _container.StartAsync(timeout.Token);
                ServerConnectionString = _container.GetConnectionString();
            }
            catch (Exception ex)
            {
                SkipReason = $"PostgreSQL is not available. Set {ConnectionStringVariable} or start Docker. ({ex.GetType().Name}: {ex.Message})";
                return;
            }
        }

        try
        {
            // Leftovers of earlier runs that were killed before they could clean up.
            foreach (var name in await ListDatabasesAsync(Prefix))
            {
                if (!name.StartsWith(RunPrefix, StringComparison.Ordinal) && IsOlderThan(name, TimeSpan.FromHours(6)))
                    await DropDatabaseAsync(name);
            }
        }
        catch (NpgsqlException ex)
        {
            SkipReason = $"PostgreSQL at {ConnectionStringVariable} is not reachable: {ex.Message}";
            ServerConnectionString = null;
        }
    }

    public async Task DisposeAsync()
    {
        if (IsAvailable)
        {
            NpgsqlConnection.ClearAllPools();
            try
            {
                foreach (var name in await ListDatabasesAsync(RunPrefix))
                    await DropDatabaseAsync(name);
            }
            catch (NpgsqlException)
            {
                // The server may already be gone; leftovers carry the run prefix and are dropped next time.
            }
        }

        if (_container is not null)
            await _container.DisposeAsync();
    }

    private static bool IsOlderThan(string name, TimeSpan age)
    {
        var stamp = name.Length >= Prefix.Length + 14 ? name.Substring(Prefix.Length, 14) : string.Empty;
        return DateTime.TryParseExact(stamp, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                   DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var created)
               && DateTime.UtcNow - created > age;
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
