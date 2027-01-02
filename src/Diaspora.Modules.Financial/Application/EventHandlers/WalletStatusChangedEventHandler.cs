using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Events;

namespace Diaspora.Modules.Financial.Application.EventHandlers;

/// <summary>
/// Announces that a wallet was activated, frozen or closed.
/// <para>
/// The translation lives in <see cref="FinancialIntegrationEventRelay"/>. One
/// handler per event rather than a switch inside one keeps each subscription independent: a failure
/// translating one fact cannot stop another being announced.
/// </para>
/// <para>
/// An organization's wallet has no one owner to tell, so everybody who may see it hears of it (1 Jan 2027). Opening one is
/// no news, as it is none to a member.
/// </para>
/// </summary>
public sealed class WalletStatusChangedEventHandler : DomainEventHandler<WalletStatusChangedDomainEvent>
{
    private readonly FinancialIntegrationEventRelay _relay;

    private readonly PaymentParties _parties;

    public WalletStatusChangedEventHandler(FinancialIntegrationEventRelay relay, PaymentParties parties)
    {
        _relay = relay;
        _parties = parties;
    }

    protected override async Task HandleAsync(
        WalletStatusChangedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        await _relay.PublishAsync(domainEvent, cancellationToken);

        if (domainEvent.OwnerType == FinancialAccountType.Organization
            && domainEvent.PreviousStatus != WalletStatus.Pending)
        {
            await _parties.TellOrganizationAsync(
                domainEvent.OwnerId,
                new OrganizationMoneyNews(
                    domainEvent.Status switch
                    {
                        WalletStatus.Frozen => OrganizationWalletNoticeKinds.WalletFrozen,
                        WalletStatus.Closed => OrganizationWalletNoticeKinds.WalletClosed,
                        _ => OrganizationWalletNoticeKinds.WalletOpen
                    },
                    domainEvent.WalletId.Value,
                    Amount: null,
                    domainEvent.Reason,
                    domainEvent.ChangedAt)
                {
                    Currency = domainEvent.Currency
                },
                cancellationToken);
        }
    }
}
