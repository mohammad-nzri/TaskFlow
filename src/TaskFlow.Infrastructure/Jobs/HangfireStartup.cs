using Hangfire;
using Hangfire.Dashboard;
using Hangfire.PostgreSql;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using TaskFlow.Infrastructure.Hosting;
using TaskFlow.Infrastructure.Identity;

namespace TaskFlow.Infrastructure.Jobs;

/// <summary>
/// Background jobs on Hangfire with PostgreSQL storage (schema <c>hangfire</c>), the recurring job
/// schedule and the dashboard for system administrators.
/// </summary>
public sealed class HangfireStartup : IStartupPipeline
{
    public const string SchemaName = "hangfire";

    public int Priority => 1100;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<HangfireOptions>(configuration.GetSection(HangfireOptions.SectionName));
        services.AddScoped<RecurringJobs>();

        var options = configuration.GetSection(HangfireOptions.SectionName).Get<HangfireOptions>() ?? new HangfireOptions();
        if (!options.Enabled)
            return;

        var connectionString = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres is required.");

        services.AddHangfire(config => config
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UsePostgreSqlStorage(
                storage => storage.UseNpgsqlConnection(connectionString),
                new PostgreSqlStorageOptions { SchemaName = SchemaName, PrepareSchemaIfNecessary = false }));

        if (options.ServerEnabled)
        {
            services.AddHangfireServer(server =>
            {
                server.WorkerCount = Math.Max(1, options.WorkerCount);
                server.ServerName = $"{Environment.MachineName}:{Environment.ProcessId}";
            });
        }

        services.AddHostedService<RecurringJobRegistrar>();
    }

    public void Configure(WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<HangfireOptions>>().Value;
        if (!options.Enabled)
            return;

        app.MapHangfireDashboard(options.DashboardPath, new DashboardOptions
        {
            DashboardTitle = "TaskFlow jobs",
            AppPath = "/",
            Authorization = [new SystemAdminDashboardFilter()],
            DisplayStorageConnectionString = false
        });
    }

    /// <summary>
    /// The dashboard can trigger and delete jobs, so it is limited to system administrators. The
    /// browser authenticates with the short-lived cookie issued by <c>POST /api/auth/jobs-dashboard-session</c>.
    /// </summary>
    private sealed class SystemAdminDashboardFilter : IDashboardAuthorizationFilter
    {
        public bool Authorize(DashboardContext context)
        {
            var user = context.GetHttpContext().User;
            return user.Identity?.IsAuthenticated == true && user.IsInRole(JwtTokenService.SystemAdminRole);
        }
    }

    private sealed class RecurringJobRegistrar : IHostedService
    {
        private readonly IRecurringJobManager _jobs;
        private readonly HangfireOptions _options;

        public RecurringJobRegistrar(IRecurringJobManager jobs, IOptions<HangfireOptions> options)
        {
            _jobs = jobs;
            _options = options.Value;
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            var utc = new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc };
            _jobs.AddOrUpdate<RecurringJobs>(RecurringJobs.DueDateReminders, j => j.SendDueDateRemindersAsync(CancellationToken.None), _options.DueDateRemindersCron, utc);
            _jobs.AddOrUpdate<RecurringJobs>(RecurringJobs.DailyDigest, j => j.SendDailyDigestAsync(CancellationToken.None), _options.DailyDigestCron, utc);
            _jobs.AddOrUpdate<RecurringJobs>(RecurringJobs.Cleanup, j => j.CleanupAsync(CancellationToken.None), _options.CleanupCron, utc);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

/// <summary>
/// Cookie used only by the jobs dashboard.
/// </summary>
public static class DashboardCookie
{
    public const string Name = "tf_jobs";

    public static bool AppliesTo(HttpRequest request, string dashboardPath) => request.Path.StartsWithSegments(dashboardPath);
}
