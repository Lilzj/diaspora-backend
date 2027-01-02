using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Events;
using Diaspora.Modules.Financial.Domain.ValueObjects;

namespace Diaspora.Modules.Financial.Application.EventHandlers;

/// <summary>
/// Ends what a payment bought when all of its money went back, and announces that it did.
/// </summary>
public sealed class RefundIssuedEventHandler : DomainEventHandler<RefundIssuedDomainEvent>
{
    private readonly PlacementSettlement _settlement;
    private readonly FinancialIntegrationEventRelay _relay;
    private readonly PaymentParties _parties;

    public RefundIssuedEventHandler(
        PlacementSettlement settlement, FinancialIntegrationEventRelay relay, PaymentParties parties)
    {
        _settlement = settlement;
        _relay = relay;
        _parties = parties;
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

        if (domainEvent.PayeeOrganizationId is { } organization)
        {
            var isGivenBack = domainEvent.Reason == RefundReason.GivenBack;

            await _parties.TellOrganizationAsync(
                organization,
                new OrganizationMoneyNews(
                    isGivenBack ? OrganizationWalletNoticeKinds.GivenBack : OrganizationWalletNoticeKinds.TakenBack,
                    domainEvent.RefundId.Value,
                    Money.FromMinorUnits(domainEvent.AmountMinorUnits, domainEvent.Currency, domainEvent.Exponent),
                    domainEvent.Description,
                    domainEvent.IssuedAt,
                    isGivenBack ? domainEvent.IssuedByUserId : null)
                {
                    PaymentIntentId = domainEvent.PaymentIntentId.Value
                },
                cancellationToken);
        }
    }
}
