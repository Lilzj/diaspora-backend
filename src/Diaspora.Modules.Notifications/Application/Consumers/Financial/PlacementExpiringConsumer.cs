using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Financial;

/// <summary>
/// A purchased placement is about to finish, and whoever paid for it hears while there is still time to add days
/// (1 Jan 2027).
/// <para>
/// B15 announces it once for each end, so more days or a pause make it heard again with the new date.
/// </para>
/// </summary>
public sealed class PlacementExpiringConsumer : ModuleEventConsumer<PlacementExpiringIntegrationEvent>
{
    public PlacementExpiringConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => FinancialConsumerConstants.SourceModule;

    protected override IEnumerable<NotificationTrigger> Translate(
        PlacementExpiringIntegrationEvent integrationEvent)
    {
        var values = Values();
        values["kind"] = integrationEvent.Kind;
        values["subjectType"] = integrationEvent.SubjectType;
        values["subjectId"] = integrationEvent.SubjectId;
        values["endsAt"] = integrationEvent.EndsAt;
        values["placementId"] = integrationEvent.PlacementId;

        yield return Trigger(
            UserId.From(integrationEvent.PurchasedByUserId),
            "purchaser",
            integrationEvent.AnnouncedAt,
            values,
            subjectType: "placement",
            subjectId: integrationEvent.PlacementId.ToString());
    }
}
