using Diaspora.Application.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Events;

namespace Diaspora.Modules.Financial.Application.EventHandlers;

/// <summary>
/// Closes what a payment was for when it was called off or ran out (24 Dec 2026). Nothing is announced: no money moved.
/// </summary>
public sealed class PaymentCancelledEventHandler : DomainEventHandler<PaymentCancelledDomainEvent>
{
    private readonly PlacementSettlement _settlement;

    public PaymentCancelledEventHandler(PlacementSettlement settlement) => _settlement = settlement;

    protected override Task HandleAsync(
        PaymentCancelledDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        return _settlement.NotPaidAsync(domainEvent.PaymentIntentId, failed: false, cancellationToken);
    }
}
