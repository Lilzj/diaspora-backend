using Diaspora.Application.Abstractions;
using Diaspora.Modules.Financial.Domain.Events;
using Diaspora.Modules.Financial.Domain.Placements;

namespace Diaspora.Modules.Financial.Application.EventHandlers;

/// <summary>
/// Announces that a paid placement stopped.
/// <para>One that nobody paid for is not announced: nobody was told of it.</para>
/// <para>
/// The translation lives in <see cref="FinancialIntegrationEventRelay"/>. One handler per event rather than a switch
/// inside one keeps each subscription independent: a failure translating one fact cannot stop another being announced.
/// </para>
/// </summary>
public sealed class PlacementEndedEventHandler : DomainEventHandler<PlacementEndedDomainEvent>
{
    private readonly IPlacementFacts _placements;
    private readonly FinancialIntegrationEventRelay _relay;

    public PlacementEndedEventHandler(IPlacementFacts placements, FinancialIntegrationEventRelay relay)
    {
        _placements = placements;
        _relay = relay;
    }

    protected override async Task HandleAsync(
        PlacementEndedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        if (domainEvent.HasRun
            || await _placements.IsPaidForAsync(domainEvent.PlacementId, cancellationToken: cancellationToken))
        {
            await _relay.PublishAsync(domainEvent, cancellationToken);
        }
    }
}
