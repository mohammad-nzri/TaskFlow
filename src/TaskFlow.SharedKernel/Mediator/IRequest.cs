namespace TaskFlow.SharedKernel.Mediator;

/// <summary>
/// Marker for a command or query that produces <typeparamref name="TResponse"/>.
/// </summary>
public interface IRequest<out TResponse>;

/// <summary>
/// Marker for a command that returns nothing meaningful.
/// </summary>
public interface IRequest : IRequest<Unit>;
