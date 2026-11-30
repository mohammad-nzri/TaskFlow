namespace TaskFlow.SharedKernel.Mediator;

public sealed class HandlerNotFoundException : InvalidOperationException
{
    public HandlerNotFoundException(Type requestType)
        : base($"No handler is registered for request '{requestType.FullName}'.")
    {
        RequestType = requestType;
    }

    public Type RequestType { get; }
}
