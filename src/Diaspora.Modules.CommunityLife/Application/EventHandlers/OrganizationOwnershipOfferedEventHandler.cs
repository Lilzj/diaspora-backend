using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Domain.Events;
using Diaspora.Modules.CommunityLife.Domain.Organizations;

namespace Diaspora.Modules.CommunityLife.Application.EventHandlers;

/// <summary>Tells a member that they have been asked to take an organization over.</summary>
public sealed class OrganizationOwnershipOfferedEventHandler
    : DomainEventHandler<OrganizationOwnershipOfferedDomainEvent>
{
    private readonly CommunityLifeIntegrationEventRelay _relay;
    private readonly IOrganizationRepository _organizations;

    public OrganizationOwnershipOfferedEventHandler(
        CommunityLifeIntegrationEventRelay relay, IOrganizationRepository organizations)
    {
        _relay = relay;
        _organizations = organizations;
    }

    protected override async Task HandleAsync(
        OrganizationOwnershipOfferedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        if (await _organizations.GetAsync(domainEvent.OrganizationId, cancellationToken) is { } organization)
        {
            await _relay.PublishOwnershipOfferedAsync(domainEvent, organization, cancellationToken);
        }
    }
}
