using Diaspora.Contracts.Financial.V1.Payments;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Marketplace.Application.Services;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Errors;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Policies;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Marketplace.Infrastructure.Payments;

/// <summary>
/// Something for sale, as a payment for it sees it (1 Jan 2027). One payment buys one of it, at the price on its page,
/// and it is sold then.
/// </summary>
public sealed class MarketplaceListingPaymentSource : IPayableSubjectSource
{
    private readonly IMarketplaceListingRepository _listings;
    private readonly ISellerProfileRepository _sellers;
    private readonly IListingStockGuard _stock;
    private readonly MarketplaceAuthorizationService _authorization;
    private readonly IClock _clock;

    public MarketplaceListingPaymentSource(
        IMarketplaceListingRepository listings,
        ISellerProfileRepository sellers,
        IListingStockGuard stock,
        MarketplaceAuthorizationService authorization,
        IClock clock)
    {
        _listings = listings;
        _sellers = sellers;
        _stock = stock;
        _authorization = authorization;
        _clock = clock;
    }

    public string SubjectType => PayableSubjectTypes.MarketplaceListing;

    public async Task<PayableSubject?> DescribeAsync(Guid subjectId, CancellationToken cancellationToken = default)
    {
        if (await _listings.GetForReadAsync(MarketplaceListingId.From(subjectId), cancellationToken) is not { } listing
            || !await _authorization.CanSeeAsync(listing, cancellationToken)
            || await _sellers.GetForReadAsync(listing.SellerId, cancellationToken) is not { } seller)
        {
            return null;
        }

        return new PayableSubject(
            seller.OwnerUserId.Value, listing.Title.Value, PriceOf(listing), StandingOf(listing, seller.CanTrade));
    }

    public async Task<Result> SettleAsync(SubjectPayment payment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payment);

        if (await _listings.GetAsync(MarketplaceListingId.From(payment.SubjectId), cancellationToken) is not { } listing)
        {
            return Result.Failure(MarketplaceErrors.ListingNotFound);
        }

        // The database decides who gets the last one.
        var held = await _stock.HoldAsync(listing, 1, payment.PaidAt, cancellationToken);

        if (held.IsFailure)
        {
            return held;
        }

        var sold = await _stock.SettleAsync(
            listing,
            1,
            payment.PaidAt,
            UserId.From(payment.PayerUserId),
            reservationId: null,
            payment.Price.Amount,
            payment.Price.Currency,
            cancellationToken);

        // One is held in the database by now, so only an exception lets go of it. It changed between the two.
        return sold.IsSuccess ? sold : throw new ConcurrencyConflictException(sold.Error.Description);
    }

    /// <summary>
    /// What one costs. A giveaway and a buying request have no price, the sum on a swap is what is added to the thing
    /// that is swapped, and an auction ends with a bid.
    /// </summary>
    private static PayablePrice? PriceOf(MarketplaceListing listing) =>
        listing.ListingType is ListingType.FixedPrice or ListingType.Negotiable or ListingType.BusinessInventory
        && listing.Price is { IsDisclosed: true, Amount: > 0 and var amount, CurrencyCode: { } currency }
            ? new PayablePrice(amount, currency)
            : null;

    private PayableStanding StandingOf(MarketplaceListing listing, bool canTrade) =>
        ListingStatusTransitions.IsTerminal(listing.Status) ? PayableStanding.Over
        : canTrade && listing.AcceptsCommitments(_clock.UtcNow) ? PayableStanding.Open
        : PayableStanding.NotNow;
}
