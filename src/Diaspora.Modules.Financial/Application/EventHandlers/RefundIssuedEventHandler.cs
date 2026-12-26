using Diaspora.Application.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Events;

namespace Diaspora.Modules.Financial.Application.EventHandlers;

/// <summary>
/// Ends what a payment bought when all of its money went back, and announces that it did.
/// </summary>
public sealed class RefundIssuedEventHandler : DomainEventHandler<RefundIssuedDomainEvent>
{
    private readonly PlacementSettlement _settlement;
    private readonly FinancialIntegrationEventRelay _relay;

    public RefundIssuedEventHandler(PlacementSettlement settlement, FinancialIntegrationEventRelay relay)
    {
        _settlement = settlement;
        _relay = relay;
    }

    protected override async Task HandleAsync(
        RefundIssuedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        if (domainEvent.IsFullRefund)
        {
            await _settlement.ReturnedAsync(domainEvent.PaymentIntentId, cancellationToken);
        }

        await _relay.PublishAsync(domainEvent, cancellationToken);
    }
}
