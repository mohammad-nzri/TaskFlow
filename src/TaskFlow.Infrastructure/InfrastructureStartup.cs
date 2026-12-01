using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TaskFlow.Application.Abstractions;
using TaskFlow.Application.Caching;
using TaskFlow.Infrastructure.Caching;
using TaskFlow.Infrastructure.Email;
using TaskFlow.Infrastructure.Identity;
using TaskFlow.Infrastructure.Persistence;
using TaskFlow.Infrastructure.Persistence.Interceptors;
using TaskFlow.Infrastructure.Seeding;
using TaskFlow.SharedKernel.Modules;

namespace TaskFlow.Infrastructure;

/// <summary>
/// PostgreSQL through EF Core, the cache (Redis or in-process), tokens, password hashing and seeding.
/// </summary>
public sealed class InfrastructureStartup : IStartupApplication
{
    public int Priority => 0;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);

        services.AddOptions<SeedOptions>()
            .Bind(configuration.GetSection(SeedOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<SeedOptions>, SeedOptionsValidator>();
        services.Configure<RedisOptions>(configuration.GetSection(RedisOptions.SectionName));
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .PostConfigure(o => o.ApplyGeneratedKeyIfMissing())
            .Validate(o => o.SigningKey.Length >= 32, "Jwt:SigningKey must be at least 32 characters long.")
            .ValidateOnStart();

        var postgres = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres is required.");

        services.AddScoped<TimestampInterceptor>();
        services.AddScoped<AuditInterceptor>();
        services.AddDbContext<AppDbContext>((sp, options) => options
            .UseNpgsql(postgres, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history"))
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(sp.GetRequiredService<TimestampInterceptor>(), sp.GetRequiredService<AuditInterceptor>()));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        var redis = configuration.GetConnectionString("Redis");
        var health = services.AddHealthChecks().AddNpgSql(postgres, name: "postgres", tags: ["ready"]);

        if (string.IsNullOrWhiteSpace(redis))
        {
            services.AddSingleton<ICacheBase, MemoryCacheBase>();
        }
        else
        {
            var redisOptions = configuration.GetSection(RedisOptions.SectionName).Get<RedisOptions>() ?? new RedisOptions();
            services.AddSingleton<IConnectionMultiplexer>(_ =>
                ConnectionMultiplexer.Connect(redisOptions.Configure(ConfigurationOptions.Parse(redis))));
            services.AddSingleton<ICacheBase, RedisCacheBase>();

            // Without Redis the API still serves every request from PostgreSQL, so the instance stays in rotation.
            health.AddRedis(sp => sp.GetRequiredService<IConnectionMultiplexer>(), name: "redis",
                failureStatus: HealthStatus.Degraded, tags: ["ready"], timeout: TimeSpan.FromSeconds(1));
        }

        services.AddSingleton<IPasswordHasher>(_ => new BCryptPasswordHasher(configuration.GetValue("Security:PasswordWorkFactor", BCryptPasswordHasher.WorkFactor)));
        services.AddSingleton<ITokenService, JwtTokenService>();
        services.AddScoped<SecurityStampValidator>();
        services.AddSingleton<IEmailSender, LoggingEmailSender>();

        services.AddScoped<DataSeeder>();
        services.AddHostedService<DatabaseInitializer>();
    }
}
