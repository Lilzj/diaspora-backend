using Diaspora.Modules.Housing.Domain.Analytics;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Events;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Domain.Policies;
using Diaspora.Modules.Housing.Domain.Reservations;
using Diaspora.Modules.Housing.Observability;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Housing.Application.Services;

/// <summary>
/// Moves a home's units to match what became of a request, and records the outcome on the home, its landlord and its
/// figures.
/// <para>
/// <b>One place, whoever ended it</b> (22 Dec 2026). A seeker, a landlord, the sweep and an erasure all end requests,
/// and each of the first three used to settle the units for itself. This is called from the request's own event and
/// from nowhere else.
/// </para>
/// <para>
/// <b>In the save that ends the request, and not before it.</b> A unit is given back by a statement of its own, which
/// outside a transaction is final the moment it runs. Settling first and saving afterwards meant that a save which
/// failed had already put a room back on the market that the request still held, and that trying again put back a
/// second one. The event is handled inside the save's own transaction, so either both happen or neither does.
/// </para>
/// <para>
/// <b>It refuses nothing.</b> The request has ended whatever the counts say; a home that is gone for good has none
/// left to put right, which is worth a line in the log and not worth keeping somebody on a list.
/// </para>
/// </summary>
public sealed class HousingUnitSettlement
{
    private readonly IHousingUnitReservationGuard _units;
    private readonly IHousingListingRepository _listings;
    private readonly ILandlordProfileRepository _landlords;
    private readonly IHousingReservationRepository _reservations;
    private readonly IHousingAnalyticsRepository _analytics;
    private readonly ILogger<HousingUnitSettlement> _logger;

    public HousingUnitSettlement(
        IHousingUnitReservationGuard units,
        IHousingListingRepository listings,
        ILandlordProfileRepository landlords,
        IHousingReservationRepository reservations,
        IHousingAnalyticsRepository analytics,
        ILogger<HousingUnitSettlement> logger)
    {
        _units = units;
        _listings = listings;
        _landlords = landlords;
        _reservations = reservations;
        _analytics = analytics;
        _logger = logger;
    }

    public async Task SettleAsync(
        HousingReservationStatusChangedDomainEvent moved, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(moved);

        if (moved.CurrentStatus == HousingReservationStatus.Occupied)
        {
            Note(moved, await _units.OccupyAsync(moved.ListingId, moved.Units, moved.ChangedAt, cancellationToken));

            await RecordOccupationAsync(moved, cancellationToken);
        }
        else if (HousingReservationStatusTransitions.IsAbandoned(moved.CurrentStatus))
        {
            Note(moved, await _units.ReleaseAsync(moved.ListingId, moved.Units, moved.ChangedAt, cancellationToken));

            await RecordAbandonedAsync(moved, cancellationToken);
        }
    }

    /// <summary>
    /// Somebody moved in. After the units have moved, because whether the home is full is part of what is announced.
    /// </summary>
    private async Task RecordOccupationAsync(
        HousingReservationStatusChangedDomainEvent moved, CancellationToken cancellationToken)
    {
        var listing = await _listings.GetAsync(moved.ListingId, cancellationToken);
        var landlord = await _landlords.GetAsync(moved.LandlordId, cancellationToken);
        var agreed = (await _reservations.GetAsync(moved.ReservationId, cancellationToken))?.Terms;
        var analytics = await _analytics.GetByListingAsync(moved.ListingId, cancellationToken);

        listing?.RecordOccupation(moved.Units, moved.SeekerUserId, moved.ReservationId, moved.ChangedAt);
        landlord?.RecordLet();
        analytics?.RecordOccupation(
            moved.ChangedAt, agreed?.AgreedRent, agreed?.CurrencyCode, agreed?.Period ?? RentPeriod.None);

        if (listing?.FirstPublishedAt is { } published)
        {
            HousingTelemetry.TimeToLetDays.Record((moved.ChangedAt - published).TotalDays);
        }

        HousingTelemetry.Occupations.Add(1);
    }

    private async Task RecordAbandonedAsync(
        HousingReservationStatusChangedDomainEvent moved, CancellationToken cancellationToken)
    {
        var analytics = await _analytics.GetByListingAsync(moved.ListingId, cancellationToken);

        analytics?.RecordReservationAbandoned(moved.ChangedAt);

        HousingTelemetry.ReservationsAbandoned.Add(
            1, new KeyValuePair<string, object?>("outcome", moved.CurrentStatus.ToString()));
    }

    private void Note(HousingReservationStatusChangedDomainEvent moved, Result<HousingListing> settled)
    {
        if (settled.IsFailure)
        {
            _logger.LogWarning(
                "The {Units} unit(s) of request {ReservationId} on home {ListingId} could not be settled: {Error}. "
                + "The request has ended all the same.",
                moved.Units,
                moved.ReservationId.Value,
                moved.ListingId.Value,
                settled.Error.Code);
        }
    }
}
