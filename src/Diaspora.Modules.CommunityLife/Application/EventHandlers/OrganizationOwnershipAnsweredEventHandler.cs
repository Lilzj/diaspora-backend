using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Domain.Events;
using Diaspora.Modules.CommunityLife.Domain.Organizations;

namespace Diaspora.Modules.CommunityLife.Application.EventHandlers;

/// <summary>Tells the owner who asked what the member said.</summary>
public sealed class OrganizationOwnershipAnsweredEventHandler
    : DomainEventHandler<OrganizationOwnershipAnsweredDomainEvent>
{
    private readonly CommunityLifeIntegrationEventRelay _relay;
    private readonly IOrganizationRepository _organizations;

    public OrganizationOwnershipAnsweredEventHandler(
        CommunityLifeIntegrationEventRelay relay, IOrganizationRepository organizations)
    {
        _relay = relay;
        _organizations = organizations;
    }

    protected override async Task HandleAsync(
        OrganizationOwnershipAnsweredDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        if (await _organizations.GetAsync(domainEvent.OrganizationId, cancellationToken) is { } organization)
        {
            await _relay.PublishOwnershipAnsweredAsync(domainEvent, organization, cancellationToken);
        }
    }
}
