using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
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
            await handler.Handle(notification, cancellationToken);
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
                await invoke(handler, notification, cancellationToken);
        }
    }
}
