namespace TaskFlow.SharedKernel.Mediator;

/// <summary>
/// Marker for an event that can be published to any number of handlers.
/// </summary>
public interface INotification;

public interface INotificationHandler<in TNotification>
    where TNotification : INotification
{
    Task Handle(TNotification notification, CancellationToken cancellationToken);
}
