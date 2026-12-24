using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Financial;

/// <summary>
/// A purchased placement finished.
/// <para>
/// B15 is careful that "lapsed, cancelled and refunded are three different things" and carries the
/// status to say which. The message states that the placement stopped; the status travels in the
/// values so a client that wants to distinguish them can, without the template asserting a
/// distinction the member did not ask about.
/// </para>
/// <para>
/// <b>One that had not started did not finish (24 Dec 2026).</b> Whoever paid for it hears that it will not start. One
/// that is paused can go on, so nothing is said about it: its buyer paused it, or hears from the moderation decision
/// that did.
/// </para>
/// </summary>
public sealed class PlacementEndedConsumer : ModuleEventConsumer<PlacementEndedIntegrationEvent>
{
    public PlacementEndedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => FinancialConsumerConstants.SourceModule;

    protected override IEnumerable<NotificationTrigger> Translate(
        PlacementEndedIntegrationEvent integrationEvent)
    {
        if (integrationEvent.Status == "Paused")
        {
            yield break;
        }

        var values = Values();
        values["kind"] = integrationEvent.Kind;
        values["status"] = integrationEvent.Status;
        values["subjectType"] = integrationEvent.SubjectType;
        values["subjectId"] = integrationEvent.SubjectId;
        values["placementId"] = integrationEvent.PlacementId;

        yield return Trigger(
            UserId.From(integrationEvent.PurchasedByUserId),
            integrationEvent.HasRun == false ? "purchaser-before-start" : "purchaser",
            integrationEvent.EndedAt,
            values,
            subjectType: "placement",
            subjectId: integrationEvent.PlacementId.ToString());
    }
}
