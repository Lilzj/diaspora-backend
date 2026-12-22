using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Domain.Events;

namespace Diaspora.Modules.CommunityLife.Application.EventHandlers;

public sealed class OrganizationWithdrawnEventHandler
    : DomainEventHandler<OrganizationWithdrawnDomainEvent>
{
    private readonly CommunityLifeIntegrationEventRelay _relay;

    public OrganizationWithdrawnEventHandler(CommunityLifeIntegrationEventRelay relay) =>
        _relay = relay;

    protected override Task HandleAsync(
        OrganizationWithdrawnDomainEvent domainEvent, CancellationToken cancellationToken) =>
        _relay.PublishAsync(domainEvent, cancellationToken);
}
