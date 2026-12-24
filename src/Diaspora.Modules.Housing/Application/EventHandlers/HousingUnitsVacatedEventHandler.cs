using Diaspora.Application.Abstractions;
using Diaspora.Modules.Housing.Domain.Events;
using Diaspora.Modules.Housing.Domain.Reservations;

namespace Diaspora.Modules.Housing.Application.EventHandlers;

/// <summary>
/// Gives back the units of a home that was let and is put on the market again.
/// <para>
/// <b>It throws when it cannot.</b> The home would otherwise be shown to people who can never ask for it, so the
/// publication goes with it.
/// </para>
/// </summary>
public sealed class HousingUnitsVacatedEventHandler : DomainEventHandler<HousingUnitsVacatedDomainEvent>
{
    private readonly IHousingUnitReservationGuard _units;

    public HousingUnitsVacatedEventHandler(IHousingUnitReservationGuard units) => _units = units;

    protected override async Task HandleAsync(
        HousingUnitsVacatedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        var vacated = await _units.VacateAsync(
            domainEvent.ListingId, domainEvent.Units, domainEvent.VacatedAt, cancellationToken);

        if (vacated.IsFailure)
        {
            throw new InvalidOperationException(
                $"The units of home {domainEvent.ListingId.Value} could not be given back: {vacated.Error.Code}.");
        }
    }
}
