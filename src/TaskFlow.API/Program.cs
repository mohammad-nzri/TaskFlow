using TaskFlow.Infrastructure.Logging;
using TaskFlow.Infrastructure.Hosting;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.AddSerilogLogging();
    builder.AddApplicationModules();

    var app = builder.Build();
    app.UseApplicationModules();

    await app.RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}

/// <summary>
/// Exposed for WebApplicationFactory in the integration tests.
/// </summary>
public partial class Program;
