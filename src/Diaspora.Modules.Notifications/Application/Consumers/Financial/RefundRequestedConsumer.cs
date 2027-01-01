using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Financial;

/// <summary>
/// Somebody who paid another member asks for it back (1 Jan 2027). Whoever was paid hears of it first, because they can
/// give it back themselves, and staff decide only when they do not.
/// <para>
/// A request about any other payment is for staff alone, and tells nobody.
/// </para>
/// </summary>
public sealed class RefundRequestedConsumer : ModuleEventConsumer<RefundRequestedIntegrationEvent>
{
    public RefundRequestedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => FinancialConsumerConstants.SourceModule;

    protected override IEnumerable<NotificationTrigger> Translate(RefundRequestedIntegrationEvent integrationEvent)
    {
        if (integrationEvent.PayeeUserId is not { } payee)
        {
            yield break;
        }

        var values = Values();

        values["amount"] = FinancialConsumerConstants.Money(
            integrationEvent.AmountMinorUnits, integrationEvent.Currency, integrationEvent.Exponent);

        values["description"] = FinancialConsumerConstants.FirstNonEmpty(integrationEvent.Description, "A payment");

        values["reasontext"] = integrationEvent.Reason switch
        {
            "Duplicate" => "They say that they paid twice. ",
            "NotDelivered" => "They say that they did not get what they paid for. ",
            _ => string.Empty
        };

        values["paymentIntentId"] = integrationEvent.PaymentIntentId;
        values["refundRequestId"] = integrationEvent.RefundRequestId;

        yield return Trigger(
            UserId.From(payee),
            "payee",
            integrationEvent.RequestedAt,
            values,
            subjectType: "refund-request",
            subjectId: integrationEvent.RefundRequestId.ToString());
    }
}
