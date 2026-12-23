using Diaspora.Application.Abstractions;
using Diaspora.Modules.Housing.Application.Services;
using Diaspora.Modules.Housing.Domain.Events;

namespace Diaspora.Modules.Housing.Application.EventHandlers;

/// <summary>
/// Settles a home's units when a reservation moves, and publishes one ending without anybody moving in.
/// <para>
/// The units first: what is free again is part of what is published.
/// </para>
/// <para>
/// Occupation is deliberately not published here: the listing own occupied event reports it, and
/// publishing both would count one letting twice in every consumer metrics.
/// </para>
/// </summary>
public sealed class HousingReservationStatusChangedEventHandler
    : DomainEventHandler<HousingReservationStatusChangedDomainEvent>
{
    private readonly HousingUnitSettlement _units;
    private readonly HousingIntegrationEventRelay _relay;

    public HousingReservationStatusChangedEventHandler(
        HousingUnitSettlement units, HousingIntegrationEventRelay relay)
    {
        _units = units;
        _relay = relay;
    }

    protected override async Task HandleAsync(
        HousingReservationStatusChangedDomainEvent domainEvent,
        CancellationToken cancellationToken)
    {
        await _units.SettleAsync(domainEvent, cancellationToken);
        await _relay.PublishAsync(domainEvent, cancellationToken);
    }
}
