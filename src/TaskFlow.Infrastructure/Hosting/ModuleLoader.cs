using System.Reflection;
using TaskFlow.SharedKernel.Modules;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace TaskFlow.Infrastructure.Hosting;

/// <summary>
/// Finds every <see cref="IStartupApplication"/> in the application's own assemblies and runs them in
/// priority order. Adding a layer or a plugin assembly to the output folder is enough to plug it in.
/// </summary>
public static class ModuleLoader
{
    private const string AssemblyPrefix = "TaskFlow.";

    public static WebApplicationBuilder AddApplicationModules(this WebApplicationBuilder builder)
    {
        var modules = DiscoverModules();

        foreach (var module in modules)
            module.ConfigureServices(builder.Services, builder.Configuration);

        builder.Services.AddSingleton(new LoadedModules(modules));
        return builder;
    }

    public static WebApplication UseApplicationModules(this WebApplication app)
    {
        var modules = app.Services.GetRequiredService<LoadedModules>();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ModuleLoader));

        foreach (var module in modules.Items)
        {
            logger.LogDebug("Configuring module {Module} (priority {Priority})", module.GetType().Name, module.Priority);
            if (module is IStartupPipeline pipeline)
                pipeline.Configure(app);
        }

        return app;
    }

    internal static IReadOnlyList<IStartupApplication> DiscoverModules()
    {
        return LoadApplicationAssemblies()
            .SelectMany(GetLoadableTypes)
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IStartupApplication).IsAssignableFrom(t))
            .Where(t => t.GetConstructor(Type.EmptyTypes) is not null)
            .Select(t => (IStartupApplication)Activator.CreateInstance(t)!)
            .OrderBy(m => m.Priority)
            .ThenBy(m => m.GetType().FullName, StringComparer.Ordinal)
            .ToList();
    }

    private static IEnumerable<Assembly> LoadApplicationAssemblies()
    {
        var loaded = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.GetName().Name?.StartsWith(AssemblyPrefix, StringComparison.Ordinal) == true)
            .ToDictionary(a => a.GetName().Name!, StringComparer.OrdinalIgnoreCase);

        // Referenced assemblies are loaded lazily, so pick up the ones that haven't been touched yet.
        foreach (var path in Directory.EnumerateFiles(AppContext.BaseDirectory, AssemblyPrefix + "*.dll"))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (loaded.ContainsKey(name) || name.EndsWith("Tests", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                loaded[name] = Assembly.Load(new AssemblyName(name));
            }
            catch (FileLoadException)
            {
            }
            catch (BadImageFormatException)
            {
            }
        }

        return loaded.Values;
    }

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null)!;
        }
    }

    private sealed record LoadedModules(IReadOnlyList<IStartupApplication> Items);
}
