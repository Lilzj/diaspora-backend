using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Financial;

/// <summary>
/// Something happened to the money of an organization that this member helps to run (1 Jan 2027).
/// <para>The contract names the one person it is for. The audience says only which of its messages it is.</para>
/// </summary>
public sealed class OrganizationWalletNoticeConsumer
    : ModuleEventConsumer<OrganizationWalletNoticeIntegrationEvent>
{
    /// <summary>The audience of the message about the wallet itself, whichever way it changed.</summary>
    internal const string WalletStatus = "WalletStatus";

    public OrganizationWalletNoticeConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => FinancialConsumerConstants.SourceModule;

    protected override IEnumerable<NotificationTrigger> Translate(
        OrganizationWalletNoticeIntegrationEvent integrationEvent)
    {
        var values = Values();

        values["organization"] = integrationEvent.OrganizationName;
        values["organizationId"] = integrationEvent.OrganizationId;

        if (integrationEvent.PaymentIntentId is { } payment)
        {
            values["paymentIntentId"] = payment;
        }

        if (integrationEvent is { AmountMinorUnits: { } amount, Currency: { } currency })
        {
            values["amount"] = FinancialConsumerConstants.Money(amount, currency, integrationEvent.Exponent);
        }

        var change = ChangeOf(integrationEvent.Kind);

        if (change is null)
        {
            values["description"] = FinancialConsumerConstants.FirstNonEmpty(integrationEvent.Text, "A payment");
        }
        else
        {
            values["currency"] = integrationEvent.Currency;
            values["statuslabel"] = change.Value.Label;
            values["nexttext"] = change.Value.Next;
            values["reason"] = FinancialConsumerConstants
                .FirstNonEmpty(integrationEvent.Text, "no reason was recorded")
                .TrimEnd('.', ' ');
        }

        yield return Trigger(
            UserId.From(integrationEvent.RecipientUserId),
            change is null ? integrationEvent.Kind : WalletStatus,
            integrationEvent.HappenedAt,
            values,
            subjectType: "organization-wallet",
            subjectId: integrationEvent.SubjectId.ToString());
    }

    /// <summary>
    /// What a wallet is now, and what those who run the organization can do. The same as for a member's own wallet: a
    /// closed one cannot be opened again, so no appeal is offered for it.
    /// </summary>
    private static (string Label, string Next)? ChangeOf(string kind) => kind switch
    {
        OrganizationWalletNoticeKinds.WalletFrozen => (
            "frozen",
            "Nobody can pay into it, and no money can leave it, until the freeze is lifted. "
                + "If you think this is wrong, you can appeal from Profile, Appeals."),
        OrganizationWalletNoticeKinds.WalletClosed => ("closed", "No money can move in or out of it any more."),
        OrganizationWalletNoticeKinds.WalletOpen => ("open again", "You can use it as normal."),
        _ => null
    };
}
