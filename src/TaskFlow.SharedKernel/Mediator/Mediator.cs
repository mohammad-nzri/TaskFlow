using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TaskFlow.SharedKernel.Mediator.Internal;

namespace TaskFlow.SharedKernel.Mediator;

public sealed class Mediator : IMediator
{
    private static readonly ConcurrentDictionary<Type, RequestHandlerWrapper> RequestWrappers = new();

    private static readonly ConcurrentDictionary<Type, Func<object, INotification, CancellationToken, Task>> Publishers = new();

    private readonly IServiceProvider _serviceProvider;

    public Mediator(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var wrapper = (RequestHandlerWrapper<TResponse>)RequestWrappers.GetOrAdd(
            request.GetType(),
            static requestType => (RequestHandlerWrapper)Activator.CreateInstance(
                typeof(RequestHandlerWrapperImpl<,>).MakeGenericType(requestType, typeof(TResponse)))!);

        return wrapper.Handle(request, _serviceProvider, cancellationToken);
    }

    public async Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
        where TNotification : INotification
    {
        ArgumentNullException.ThrowIfNull(notification);

        var handlers = _serviceProvider.GetServices<INotificationHandler<TNotification>>();
        foreach (var handler in handlers)
        {
            await RunHandlerAsync(handler, notification, () => handler.Handle(notification, cancellationToken));
        }
    }

    public async Task PublishEvent(INotification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var handlerType = typeof(INotificationHandler<>).MakeGenericType(notification.GetType());
        var invoke = Publishers.GetOrAdd(notification.GetType(), static type =>
        {
            var method = typeof(INotificationHandler<>).MakeGenericType(type).GetMethod("Handle")!;
            return (handler, n, ct) => (Task)method.Invoke(handler, [n, ct])!;
        });

        foreach (var handler in _serviceProvider.GetServices(handlerType))
        {
            if (handler is not null)
                await RunHandlerAsync(handler, notification, () => invoke(handler, notification, cancellationToken));
        }
    }

    private async Task RunHandlerAsync(object handler, INotification notification, Func<Task> handle)
    {
        try
        {
            await handle();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var logger = _serviceProvider.GetService<ILogger<Mediator>>() ?? NullLogger<Mediator>.Instance;
            logger.LogError(ex, "Handler {Handler} failed for {Notification}; the change itself is already saved",
                handler.GetType().Name, notification.GetType().Name);
        }
    }
}
