using Microsoft.AspNetCore.Builder;
using TaskFlow.SharedKernel.Modules;

namespace TaskFlow.Infrastructure.Hosting;

/// <summary>
/// A startup module that also contributes middleware or endpoints to the HTTP pipeline.
/// </summary>
public interface IStartupPipeline : IStartupApplication
{
    void Configure(WebApplication app);
}
