using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace TaskFlow.SharedKernel.Mediator;

public static class MediatorServiceCollectionExtensions
{
    /// <summary>
    /// Registers the mediator and every request/notification handler found in <paramref name="assemblies"/>.
    /// Handlers are registered as scoped so they can depend on repositories and the current user.
    /// </summary>
    public static IServiceCollection AddMediator(this IServiceCollection services, params Assembly[] assemblies)
    {
        services.TryAddScoped<IMediator, Mediator>();

        var handlerInterfaces = new[] { typeof(IRequestHandler<,>), typeof(INotificationHandler<>) };

        foreach (var type in assemblies.SelectMany(SafeGetTypes))
        {
            if (type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition)
                continue;

            foreach (var contract in type.GetInterfaces())
            {
                if (!contract.IsGenericType || !handlerInterfaces.Contains(contract.GetGenericTypeDefinition()))
                    continue;

                services.TryAddEnumerable(ServiceDescriptor.Scoped(contract, type));
            }
        }

        return services;
    }

    private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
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
}
