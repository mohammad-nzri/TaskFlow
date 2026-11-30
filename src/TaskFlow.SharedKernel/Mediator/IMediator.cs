namespace TaskFlow.SharedKernel.Mediator;

/// <summary>
/// Dispatches requests to a single handler and notifications to all registered handlers.
/// </summary>
public interface IMediator
{
    Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default);

    Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
        where TNotification : INotification;
}
