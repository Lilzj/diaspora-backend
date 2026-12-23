using Diaspora.Application.Abstractions;
using Diaspora.Modules.Housing.Domain.Events;

namespace Diaspora.Modules.Housing.Application.EventHandlers;

/// <summary>
/// Tells the rest of the platform a home was archived (22 Dec 2026).
/// <para>
/// Beside <see cref="HousingListingStatusChangedCountEventHandler"/>, which hears the same event and keeps the counts.
/// </para>
/// </summary>
public sealed class HousingListingArchivedRelayEventHandler
    : DomainEventHandler<HousingListingStatusChangedDomainEvent>
{
    private readonly HousingIntegrationEventRelay _relay;

    public HousingListingArchivedRelayEventHandler(HousingIntegrationEventRelay relay) => _relay = relay;

    protected override Task HandleAsync(
        HousingListingStatusChangedDomainEvent domainEvent, CancellationToken cancellationToken) =>
        _relay.PublishAsync(domainEvent, cancellationToken);
}
