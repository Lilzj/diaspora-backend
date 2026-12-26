using Diaspora.Application.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Events;

namespace Diaspora.Modules.Financial.Application.EventHandlers;

/// <summary>
/// Closes what a payment was for when it did not go through, and announces it.
/// </summary>
public sealed class PaymentFailedEventHandler : DomainEventHandler<PaymentFailedDomainEvent>
{
    private readonly PlacementSettlement _settlement;
    private readonly FinancialIntegrationEventRelay _relay;

    public PaymentFailedEventHandler(PlacementSettlement settlement, FinancialIntegrationEventRelay relay)
    {
        _settlement = settlement;
        _relay = relay;
    }

    protected override async Task HandleAsync(
        PaymentFailedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        await _settlement.NotPaidAsync(domainEvent.PaymentIntentId, failed: true, cancellationToken);
        await _relay.PublishAsync(domainEvent, cancellationToken);
    }
}
