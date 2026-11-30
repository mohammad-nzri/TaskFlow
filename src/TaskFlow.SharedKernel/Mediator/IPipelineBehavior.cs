namespace TaskFlow.SharedKernel.Mediator;

public delegate Task<TResponse> RequestHandlerDelegate<TResponse>();

/// <summary>
/// Wraps the handling of a request. Behaviors run in registration order, outermost first, and are used
/// for cross-cutting concerns such as validation.
/// </summary>
public interface IPipelineBehavior<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken);
}
