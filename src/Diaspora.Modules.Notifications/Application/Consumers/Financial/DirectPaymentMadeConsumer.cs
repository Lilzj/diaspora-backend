using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Financial;

/// <summary>
/// One member paid another (1 Jan 2027): news for whoever was paid, and a receipt for whoever paid.
/// <para>
/// Neither names the other. This module knows no names, and both are a tap away on the payment's own page.
/// </para>
/// </summary>
public sealed class DirectPaymentMadeConsumer : ModuleEventConsumer<DirectPaymentMadeIntegrationEvent>
{
    public DirectPaymentMadeConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => FinancialConsumerConstants.SourceModule;

    protected override IEnumerable<NotificationTrigger> Translate(DirectPaymentMadeIntegrationEvent integrationEvent)
    {
        var values = Values();

        values["amount"] = FinancialConsumerConstants.Money(
            integrationEvent.AmountMinorUnits, integrationEvent.Currency, integrationEvent.Exponent);

        values["description"] = integrationEvent.Description;
        values["paymentIntentId"] = integrationEvent.PaymentIntentId;

        if (integrationEvent.PayeeUserId is { } payee)
        {
            yield return Trigger(
                UserId.From(payee),
                "payee",
                integrationEvent.PaidAt,
                values,
                subjectType: "payment",
                subjectId: integrationEvent.PaymentIntentId.ToString());
        }

        yield return Trigger(
            UserId.From(integrationEvent.PayerUserId),
            "payer",
            integrationEvent.PaidAt,
            values,
            subjectType: "payment",
            subjectId: integrationEvent.PaymentIntentId.ToString());
    }
}
