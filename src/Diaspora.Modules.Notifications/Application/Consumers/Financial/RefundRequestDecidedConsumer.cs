using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Financial;

/// <summary>
/// Staff answered a member's refund request (7 Nov 2026).
/// <para>
/// <b>The event was published from the start and nothing consumed it,</b> so a member who asked for
/// their money back heard nothing either way: an approval surfaced only as the refund receipt, and a
/// refusal not at all. The member now reads the answer and the staff member's note, and, when the
/// answer is no, that they can appeal.
/// </para>
/// <para>
/// Only an approval or a refusal is an answer. A withdrawal is the member's own act and is not
/// published as a decision; anything else is ignored rather than announced in words that may be wrong.
/// </para>
/// </summary>
public sealed class RefundRequestDecidedConsumer : ModuleEventConsumer<RefundRequestDecidedIntegrationEvent>
{
    public RefundRequestDecidedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => FinancialConsumerConstants.SourceModule;

    protected override IEnumerable<NotificationTrigger> Translate(
        RefundRequestDecidedIntegrationEvent integrationEvent)
    {
        var approved = string.Equals(integrationEvent.Decision, "Approved", StringComparison.OrdinalIgnoreCase);
        var rejected = string.Equals(integrationEvent.Decision, "Rejected", StringComparison.OrdinalIgnoreCase);

        if (!approved && !rejected)
        {
            yield break;
        }

        var values = Values();
        values["amount"] = FinancialConsumerConstants.Money(
            integrationEvent.AmountMinorUnits, integrationEvent.Currency, integrationEvent.Exponent);

        values["outcome"] = approved ? "approved" : "turned down";

        values["notetext"] = string.IsNullOrWhiteSpace(integrationEvent.DecisionNote)
            ? string.Empty
            : $"Diaspora's note: {integrationEvent.DecisionNote.Trim().TrimEnd('.')}. ";

        values["nexttext"] = approved
            ? WhereItIs(integrationEvent)
            : "If you think this is wrong, you can appeal from Profile, Appeals.";

        values["paymentIntentId"] = integrationEvent.PaymentIntentId;
        values["refundRequestId"] = integrationEvent.RefundRequestId;
        values["decision"] = integrationEvent.Decision;

        yield return Trigger(
            UserId.From(integrationEvent.RequestedByUserId),
            "requester",
            integrationEvent.DecidedAt,
            values,
            subjectType: "refund-request",
            subjectId: integrationEvent.RefundRequestId.ToString());

        // Whoever was paid heard that the money was asked for, and waits for the end of it. Of an approval they hear
        // from the refund itself, which took the money out of their wallet.
        if (rejected && integrationEvent.PayeeUserId is { } payee)
        {
            var payeeValues = Values();

            payeeValues["amount"] = values["amount"];
            payeeValues["description"] = FinancialConsumerConstants.FirstNonEmpty(integrationEvent.Description, "A payment");
            payeeValues["paymentIntentId"] = integrationEvent.PaymentIntentId;

            yield return Trigger(
                UserId.From(payee),
                "payee",
                integrationEvent.DecidedAt,
                payeeValues,
                subjectType: "refund-request",
                subjectId: integrationEvent.RefundRequestId.ToString());
        }
    }

    /// <summary>
    /// A payment between two members goes from wallet to wallet, so it is there already. It can be less than was asked
    /// for: no more comes back than is left in the other wallet.
    /// </summary>
    private static string WhereItIs(RefundRequestDecidedIntegrationEvent integrationEvent)
    {
        if (integrationEvent.Purpose != "DirectPayment")
        {
            return "The refund is on its way back to you.";
        }

        return integrationEvent.RefundedMinorUnits is { } refunded && refunded < integrationEvent.AmountMinorUnits
            ? $"{FinancialConsumerConstants.MoneyInWords(refunded, integrationEvent.Currency, integrationEvent.Exponent)} "
                + "is back in your wallet. There was no more left in the wallet that you had paid it into."
            : "The money is back in your wallet.";
    }
}
