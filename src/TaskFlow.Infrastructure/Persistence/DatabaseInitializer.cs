using Hangfire.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using TaskFlow.Infrastructure.Jobs;
using TaskFlow.Infrastructure.Seeding;

namespace TaskFlow.Infrastructure.Persistence;

/// <summary>
/// Applies pending EF Core migrations and seeds an empty database when the host starts. Disable with
/// <c>Database:MigrateOnStartup=false</c> when migrations are applied by the deployment pipeline.
/// </summary>
/// <remarks>
/// Also installs the Hangfire schema. It runs here rather than in the Hangfire storage constructor so
/// that a fresh database is created by the migrations first; this hosted service is registered before
/// the Hangfire server, and hosted services start in registration order.
/// </remarks>
internal sealed class DatabaseInitializer : IHostedService
{
    private readonly IServiceProvider _services;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DatabaseInitializer> _logger;

    public DatabaseInitializer(IServiceProvider services, IConfiguration configuration, ILogger<DatabaseInitializer> logger)
    {
        _services = services;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_configuration.GetValue("Database:MigrateOnStartup", true))
            await MigrateAndSeedAsync(cancellationToken);

        var hangfire = _services.GetRequiredService<IOptions<HangfireOptions>>().Value;
        if (hangfire.Enabled)
        {
            await using var connection = new NpgsqlConnection(_configuration.GetConnectionString("Postgres"));
            await connection.OpenAsync(cancellationToken);
            PostgreSqlObjectsInstaller.Install(connection, HangfireStartup.SchemaName);
        }
    }

    private async Task MigrateAndSeedAsync(CancellationToken cancellationToken)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        if (pending.Count > 0)
        {
            _logger.LogInformation("Applying {Count} migration(s): {Migrations}", pending.Count, string.Join(", ", pending));
            await db.Database.MigrateAsync(cancellationToken);
        }

        await scope.ServiceProvider.GetRequiredService<DataSeeder>().SeedAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
