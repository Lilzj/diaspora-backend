using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.UnitTests.Persistence.Transactions;

/// <summary>Does something about each event, on the context that is being saved, as a real handler does.</summary>
public sealed class ActingDomainEventDispatcher : IDomainEventDispatcher
{
    public Action<IDomainEvent> Handles { get; set; } = _ => { };

    public Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default)
    {
        foreach (var domainEvent in domainEvents)
        {
            Handles(domainEvent);
        }

        return Task.CompletedTask;
    }
}
