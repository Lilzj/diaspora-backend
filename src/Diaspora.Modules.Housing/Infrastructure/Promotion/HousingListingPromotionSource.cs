using Diaspora.Contracts.Financial.V1.Placements;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Domain.Policies;

namespace Diaspora.Modules.Housing.Infrastructure.Promotion;

/// <summary>
/// A home, as a promotion of it sees it (1 Jan 2027). Its landlord promotes it while it is to let. One that is let can
/// come back, and is promoted again when it does.
/// </summary>
public sealed class HousingListingPromotionSource : IPromotableSubjectSource
{
    private readonly IHousingListingRepository _listings;
    private readonly ILandlordProfileRepository _landlords;

    public HousingListingPromotionSource(IHousingListingRepository listings, ILandlordProfileRepository landlords)
    {
        _listings = listings;
        _landlords = landlords;
    }

    public string SubjectType => PromotableSubjectTypes.HousingListing;

    public async Task<PromotableSubject?> DescribeAsync(
        Guid subjectId, Guid memberId, CancellationToken cancellationToken = default)
    {
        if (await _listings.GetForReadAsync(HousingListingId.From(subjectId), cancellationToken) is not { } listing)
        {
            return null;
        }

        var landlord = await _landlords.GetForReadAsync(listing.LandlordId, cancellationToken);

        return new PromotableSubject(
            landlord?.OwnerUserId.Value == memberId, StandingOf(listing, landlord?.CanLet == true));
    }

    private static PromotableStanding StandingOf(HousingListing listing, bool canLet) =>
        listing.Status == HousingListingStatus.Occupied || HousingListingStatusTransitions.IsTerminal(listing.Status)
            ? PromotableStanding.Over
            : canLet && listing.IsDiscoverable ? PromotableStanding.Live : PromotableStanding.NotLive;
}
