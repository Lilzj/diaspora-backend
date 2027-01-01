using Diaspora.Contracts.Financial.V1.Payments;
using Diaspora.Modules.Housing.Application.Services;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Domain.Policies;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Housing.Infrastructure.Payments;

/// <summary>
/// A home, as a payment for it sees it (1 Jan 2027). What is paid here is its deposit, once by each person, and by no
/// more people than there are places free.
/// <para>
/// <b>The home stays as it is.</b> Who moves in is for the landlord to say, who hears of the payment and can give it
/// back.
/// </para>
/// </summary>
public sealed class HousingListingPaymentSource : IPayableSubjectSource
{
    private readonly IHousingListingRepository _listings;
    private readonly ILandlordProfileRepository _landlords;
    private readonly HousingAuthorizationService _authorization;
    private readonly IClock _clock;

    public HousingListingPaymentSource(
        IHousingListingRepository listings,
        ILandlordProfileRepository landlords,
        HousingAuthorizationService authorization,
        IClock clock)
    {
        _listings = listings;
        _landlords = landlords;
        _authorization = authorization;
        _clock = clock;
    }

    public string SubjectType => PayableSubjectTypes.HousingListing;

    public async Task<PayableSubject?> DescribeAsync(Guid subjectId, CancellationToken cancellationToken = default)
    {
        if (await _listings.GetForReadAsync(HousingListingId.From(subjectId), cancellationToken) is not { } listing
            || !await _authorization.CanSeeAsync(listing, cancellationToken)
            || await _landlords.GetForReadAsync(listing.LandlordId, cancellationToken) is not { } landlord)
        {
            return null;
        }

        return new PayableSubject(
            landlord.OwnerUserId.Value,
            $"Deposit for {listing.Title.Value}",
            DepositOf(listing),
            StandingOf(listing, landlord.CanLet))
        {
            OncePerPayer = true,
            Places = listing.Availability.AvailableUnits,

            // A home that was let and is offered again is published again. Deposits from before are not for this time.
            OfferedSince = listing.PublishedAt
        };
    }

    public Task<Result> SettleAsync(SubjectPayment payment, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Success());

    private static PayablePrice? DepositOf(HousingListing listing) =>
        listing.Price is { IsDisclosed: true, DepositAmount: > 0 and var deposit, CurrencyCode: { } currency }
            ? new PayablePrice(deposit, currency)
            : null;

    private PayableStanding StandingOf(HousingListing listing, bool canLet) =>
        listing.Status == HousingListingStatus.Occupied || HousingListingStatusTransitions.IsTerminal(listing.Status)
            ? PayableStanding.Over
            : canLet && listing.AcceptsReservations(_clock.UtcNow) ? PayableStanding.Open : PayableStanding.NotNow;
}
