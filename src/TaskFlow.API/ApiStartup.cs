using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using TaskFlow.API.Extensions;
using TaskFlow.API.Hubs;
using TaskFlow.API.Middleware;
using TaskFlow.Infrastructure.Hosting;
using Serilog;

namespace TaskFlow.API;

/// <summary>
/// HTTP concerns of the API: controllers, JWT, policies, SignalR, Swagger, error handling, rate limits
/// and health checks.
/// </summary>
public sealed class ApiStartup : IStartupPipeline
{
    public int Priority => 1000;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddApiControllers();
        services.AddJwtAuthentication();
        services.AddApiRateLimiting();
        services.AddRealtime(configuration);
        services.AddClientCors(configuration);
        services.AddSwaggerDocumentation();
    }

    public void Configure(WebApplication app)
    {
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseSerilogRequestLogging();
        app.UseMiddleware<ExceptionHandlingMiddleware>();

        if (app.Environment.IsDevelopment() || app.Configuration.GetValue("Swagger:Enabled", false))
        {
            app.UseSwagger();
            app.UseSwaggerUI(options =>
            {
                options.SwaggerEndpoint("/swagger/v1/swagger.json", "TaskFlow API v1");
                options.DocumentTitle = "TaskFlow API";
                options.EnablePersistAuthorization();
                options.DisplayRequestDuration();
            });
        }

        app.UseWhen(context => context.Request.Path.StartsWithSegments("/api"), api => api.UseStatusCodePages());

        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseRouting();
        app.UseCors(ServiceCollectionExtensions.CorsPolicy);
        app.UseAuthentication();
        app.UseRateLimiter();
        app.UseAuthorization();

        app.MapControllers().RequireRateLimiting(ServiceCollectionExtensions.ApiRateLimitPolicy);
        app.MapHub<NotificationsHub>("/hubs/notifications");

        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false, ResponseWriter = HealthCheckResponses.WriteAsync });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready"), ResponseWriter = HealthCheckResponses.WriteAsync });
    }
}
