using Diaspora.Application.Abstractions;
using Diaspora.Modules.Jobs.Domain.Events;

namespace Diaspora.Modules.Jobs.Application.EventHandlers;

/// <summary>
/// An interview was called off. Publishes the contract that tells the other side (22 Dec 2026): the event had
/// always been raised, and nothing handled it.
/// </summary>
public sealed class InterviewCancelledEventHandler
    : DomainEventHandler<InterviewCancelledDomainEvent>
{
    private readonly JobIntegrationEventRelay _relay;

    public InterviewCancelledEventHandler(JobIntegrationEventRelay relay) => _relay = relay;

    protected override Task HandleAsync(
        InterviewCancelledDomainEvent domainEvent, CancellationToken cancellationToken) =>
        _relay.PublishAsync(domainEvent, cancellationToken);
}
