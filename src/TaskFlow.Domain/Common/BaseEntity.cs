using TaskFlow.SharedKernel.Ids;
using TaskFlow.SharedKernel.Mediator;

namespace TaskFlow.Domain.Common;

public abstract class BaseEntity
{
    private readonly List<INotification> _domainEvents = [];

    public Guid Id { get; protected set; } = SequentialGuid.NewGuid();

    /// <summary>
    /// Events raised by this entity since it was loaded. They are published after the changes are saved
    /// (or after the surrounding transaction commits), so handlers never see uncommitted state.
    /// </summary>
    public IReadOnlyCollection<INotification> DomainEvents => _domainEvents;

    protected void Raise(INotification domainEvent) => _domainEvents.Add(domainEvent);

    public void ClearDomainEvents() => _domainEvents.Clear();
}
