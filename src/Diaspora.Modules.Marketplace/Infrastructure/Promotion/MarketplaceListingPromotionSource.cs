using Diaspora.Contracts.Financial.V1.Placements;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Policies;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Marketplace.Infrastructure.Promotion;

/// <summary>
/// Something for sale, as a promotion of it sees it (1 Jan 2027). Its seller promotes it while it is in the search,
/// which it leaves when its time is up and when its seller may not trade.
/// </summary>
public sealed class MarketplaceListingPromotionSource : IPromotableSubjectSource
{
    private readonly IMarketplaceListingRepository _listings;
    private readonly ISellerProfileRepository _sellers;
    private readonly IClock _clock;

    public MarketplaceListingPromotionSource(
        IMarketplaceListingRepository listings, ISellerProfileRepository sellers, IClock clock)
    {
        _listings = listings;
        _sellers = sellers;
        _clock = clock;
    }

    public string SubjectType => PromotableSubjectTypes.MarketplaceListing;

    public async Task<PromotableSubject?> DescribeAsync(
        Guid subjectId, Guid memberId, CancellationToken cancellationToken = default)
    {
        if (await _listings.GetForReadAsync(MarketplaceListingId.From(subjectId), cancellationToken) is not { } listing)
        {
            return null;
        }

        var seller = await _sellers.GetForReadAsync(listing.SellerId, cancellationToken);

        return new PromotableSubject(
            seller?.OwnerUserId.Value == memberId, StandingOf(listing, seller?.CanTrade == true));
    }

    private PromotableStanding StandingOf(MarketplaceListing listing, bool canTrade) =>
        ListingStatusTransitions.IsTerminal(listing.Status) ? PromotableStanding.Over
        : canTrade && listing.IsDiscoverable && (listing.ExpiresAt is not { } until || until > _clock.UtcNow)
            ? PromotableStanding.Live
            : PromotableStanding.NotLive;
}
