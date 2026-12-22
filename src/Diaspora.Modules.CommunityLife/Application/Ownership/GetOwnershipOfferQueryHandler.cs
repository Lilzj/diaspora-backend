using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Ownership;

/// <summary>Reads the last offer an organization's owners made, for somebody it concerns.</summary>
public sealed class GetOwnershipOfferQueryHandler
    : IQueryHandler<GetOwnershipOfferQuery, OwnershipOfferResponse?>
{
    private readonly IOrganizationOwnershipOfferRepository _offers;
    private readonly OwnershipOfferReadContext _read;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IClock _clock;

    public GetOwnershipOfferQueryHandler(
        IOrganizationOwnershipOfferRepository offers,
        OwnershipOfferReadContext read,
        CommunityLifeAuthorizationService authorization,
        IClock clock)
    {
        _offers = offers;
        _read = read;
        _authorization = authorization;
        _clock = clock;
    }

    public async Task<Result<OwnershipOfferResponse?>> Handle(
        GetOwnershipOfferQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var caller = _authorization.RequireCaller();

        if (caller.IsFailure)
        {
            return Result.Failure<OwnershipOfferResponse?>(caller.Error);
        }

        var offer = await _offers.FindLatestAsync(
            OrganizationId.From(query.OrganizationId), cancellationToken);

        return Result.Success(
            offer is not null && await ConcernsAsync(offer, caller.Value, cancellationToken)
                ? await _read.ToResponseAsync(offer, caller.Value, cancellationToken)
                : null);
    }

    /// <summary>
    /// The member who was asked, for as long as they can answer. An owner too, and for longer: that
    /// somebody said no, or never answered, is what they need to know before they ask somebody else.
    /// </summary>
    private async Task<bool> ConcernsAsync(
        OrganizationOwnershipOffer offer, UserId reader, CancellationToken cancellationToken)
    {
        var isOpen = await _read.IsOpenAsync(offer, cancellationToken);

        if (offer.OfferedTo == reader)
        {
            return isOpen;
        }

        if (!isOpen && offer.StatusAt(_clock.UtcNow)
                is not (OwnershipOfferStatus.Declined or OwnershipOfferStatus.Expired))
        {
            return false;
        }

        var membership = await _authorization.FindMembershipAsync(
            offer.OrganizationId, cancellationToken);

        return membership?.Role == MembershipRole.Owner;
    }
}
