using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Events;
using Diaspora.Modules.CommunityLife.Domain.Organizations;

namespace Diaspora.Modules.CommunityLife.Application.EventHandlers;

/// <summary>
/// Tells a member that they have been given a bigger role (22 Dec 2026). Until then they found out from
/// what the app let them do.
/// <para>
/// <b>Nobody is told of a smaller one.</b> Being stood down is for the organization to say, as a removal
/// is. Nor of a role on an invitation, which is part of the invitation, nor of what they did themselves:
/// an owner is always somebody who said yes.
/// </para>
/// </summary>
public sealed class OrganizationRoleNoticeEventHandler
    : DomainEventHandler<OrganizationMembershipRoleChangedDomainEvent>
{
    private readonly CommunityLifeIntegrationEventRelay _relay;
    private readonly IOrganizationRepository _organizations;

    public OrganizationRoleNoticeEventHandler(
        CommunityLifeIntegrationEventRelay relay, IOrganizationRepository organizations)
    {
        _relay = relay;
        _organizations = organizations;
    }

    protected override async Task HandleAsync(
        OrganizationMembershipRoleChangedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        if (domainEvent.Status != MembershipStatus.Active
            || domainEvent.CurrentRole <= domainEvent.PreviousRole
            || domainEvent.ChangedBy == domainEvent.MemberUserId)
        {
            return;
        }

        if (await _organizations.GetAsync(domainEvent.OrganizationId, cancellationToken) is { } organization)
        {
            await _relay.PublishRoleRaisedAsync(domainEvent, organization, cancellationToken);
        }
    }
}
