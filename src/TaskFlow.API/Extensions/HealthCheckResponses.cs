using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace TaskFlow.API.Extensions;

internal static class HealthCheckResponses
{
    /// <summary>
    /// Compact JSON body: overall status plus one entry per check, without exception details.
    /// </summary>
    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString(),
            durationMs = (int)report.TotalDuration.TotalMilliseconds,
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString(),
                durationMs = (int)e.Value.Duration.TotalMilliseconds
            })
        });
    }
}
