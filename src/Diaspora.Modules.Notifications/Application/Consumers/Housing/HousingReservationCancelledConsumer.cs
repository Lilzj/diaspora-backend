using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Housing;

/// <summary>
/// A housing reservation ended.
/// <para>
/// Named with the <c>Housing</c> prefix because Marketplace publishes a contract with the same type
/// name, and two consumers called <c>ReservationCancelledConsumer</c> in one assembly is a
/// disambiguation somebody would have to make at three in the morning.
/// </para>
/// <para>
/// <b>The side that did not end it is told</b> (22 Dec 2026). A seeker used to be told "your reservation has
/// ended" about one they had just withdrawn themselves, and the landlord who was holding a home for them was told
/// nothing.
/// </para>
/// <para>
/// The outcome travels as a value: one the landlord refused, one they released and one that simply expired are
/// different messages, and only the template should decide which. When the landlord has closed their account it was
/// none of those, and the seeker is told that instead.
/// </para>
/// </summary>
public sealed class HousingReservationCancelledConsumer
    : ModuleEventConsumer<ReservationCancelledIntegrationEvent>
{
    public HousingReservationCancelledConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "Housing";

    protected override IEnumerable<NotificationTrigger> Translate(
        ReservationCancelledIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (integrationEvent.CancelledBy == integrationEvent.SeekerUserId)
        {
            // One published before the contract named the home and its owner cannot say which it was, or to whom.
            if (integrationEvent.LandlordUserId is { } landlord
                && !string.IsNullOrWhiteSpace(integrationEvent.ListingTitle))
            {
                yield return Ended(integrationEvent, landlord, "landlord");
            }

            yield break;
        }

        if (integrationEvent.LandlordClosed && !string.IsNullOrWhiteSpace(integrationEvent.ListingTitle))
        {
            yield return Ended(integrationEvent, integrationEvent.SeekerUserId, "seeker-landlord-closed");
            yield break;
        }

        var values = Values();
        values["outcome"] = integrationEvent.Outcome;
        values["units"] = integrationEvent.Units;
        values["reason"] = integrationEvent.Reason ?? string.Empty;
        values["listingId"] = integrationEvent.ListingId;

        yield return Trigger(
            UserId.From(integrationEvent.SeekerUserId),
            "seeker",
            integrationEvent.CancelledAt,
            values,
            subjectType: "housing",
            subjectId: integrationEvent.ListingId.ToString());
    }

    /// <summary>
    /// About the request and not the home: two members may take back their requests for one home in the same hour,
    /// and its landlord hears about both.
    /// </summary>
    private NotificationTrigger Ended(
        ReservationCancelledIntegrationEvent integrationEvent, Guid member, string audience)
    {
        var values = Values();
        values["listingTitle"] = integrationEvent.ListingTitle;
        values["listingId"] = integrationEvent.ListingId;

        return Trigger(
            UserId.From(member),
            audience,
            integrationEvent.CancelledAt,
            values,
            subjectType: "reservation",
            subjectId: integrationEvent.ReservationId.ToString());
    }
}
