using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>
/// What an offer to hand an organization over means now.
/// <para>
/// <b>Its date is not the only thing that ends one.</b> The organization may have been archived, whoever
/// offered it may no longer own it, and the member who was asked may have left. Each is asked here, when it
/// matters, so nothing has to hunt for open offers when one of them happens.
/// </para>
/// </summary>
public sealed class OwnershipOfferReadContext
{
    private readonly IOrganizationOwnershipOfferRepository _offers;
    private readonly IOrganizationRepository _organizations;
    private readonly IOrganizationMembershipRepository _memberships;
    private readonly IMemberProfileService _members;
    private readonly IClock _clock;

    public OwnershipOfferReadContext(
        IOrganizationOwnershipOfferRepository offers,
        IOrganizationRepository organizations,
        IOrganizationMembershipRepository memberships,
        IMemberProfileService members,
        IClock clock)
    {
        _offers = offers;
        _organizations = organizations;
        _memberships = memberships;
        _members = members;
        _clock = clock;
    }

    /// <summary>Whether an offer can still be answered.</summary>
    public async Task<bool> IsOpenAsync(
        OrganizationOwnershipOffer offer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(offer);

        if (!offer.IsOpenAt(_clock.UtcNow))
        {
            return false;
        }

        var organization = await _organizations.GetAsync(offer.OrganizationId, cancellationToken);

        if (organization is null || organization.Status == OrganizationStatus.Archived)
        {
            return false;
        }

        var owner = await _memberships.FindCurrentAsync(
            offer.OrganizationId, offer.OfferedBy, cancellationToken);

        return owner?.Role == MembershipRole.Owner
            && await _memberships.FindCurrentAsync(
                offer.OrganizationId, offer.OfferedTo, cancellationToken) is not null;
    }

    /// <summary>
    /// The offer this member can answer, or null.
    /// <para>
    /// One made to somebody else is null as well, so that nobody learns there is one.
    /// </para>
    /// </summary>
    public async Task<OrganizationOwnershipOffer?> FindToAnswerAsync(
        Guid organizationId, Guid offerId, UserId member, CancellationToken cancellationToken = default)
    {
        var offer = await _offers.FindLatestAsync(
            OrganizationId.From(organizationId), cancellationToken);

        return offer is not null
            && offer.Id.Value == offerId
            && offer.OfferedTo == member
            && await IsOpenAsync(offer, cancellationToken)
                ? offer
                : null;
    }

    public async Task<OwnershipOfferResponse> ToResponseAsync(
        OrganizationOwnershipOffer offer, UserId reader, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(offer);

        var organization = await _organizations.GetAsync(offer.OrganizationId, cancellationToken);
        var profiles = await _members.ResolveAsync([offer.OfferedBy, offer.OfferedTo], cancellationToken);

        return new OwnershipOfferResponse
        {
            OfferId = offer.Id.Value,
            OrganizationId = offer.OrganizationId.Value,
            OrganizationName = organization?.Name.Value ?? string.Empty,
            Status = offer.StatusAt(_clock.UtcNow).ToString(),
            IsForYou = offer.OfferedTo == reader,
            OfferedByName = profiles.GetValueOrDefault(offer.OfferedBy.Value)?.DisplayName,
            OfferedToName = profiles.GetValueOrDefault(offer.OfferedTo.Value)?.DisplayName,
            Message = offer.Message,
            DeclineReason = offer.DeclineReason,
            OfferedAt = offer.OfferedAt,
            ExpiresAt = offer.ExpiresAt,
            AnsweredAt = offer.AnsweredAt
        };
    }
}
