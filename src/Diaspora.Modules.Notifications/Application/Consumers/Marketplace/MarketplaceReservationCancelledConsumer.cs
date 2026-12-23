using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Marketplace;

/// <summary>
/// A reservation of something for sale ended before it was collected (22 Dec 2026).
/// <para>
/// <b>The side that did not call it off is told.</b> A buyer whose reservation is cancelled would otherwise go to
/// collect something nobody is holding for them, and a seller would go on holding it.
/// </para>
/// <para>
/// One that ran out of time tells nobody: the buyer let it pass, and the listing is back on sale without the seller
/// doing anything.
/// </para>
/// </summary>
public sealed class MarketplaceReservationCancelledConsumer : ModuleEventConsumer<ReservationCancelledIntegrationEvent>
{
    public MarketplaceReservationCancelledConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "Marketplace";

    protected override IEnumerable<NotificationTrigger> Translate(
        ReservationCancelledIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // One published before the contract named the listing cannot say what it was for.
        if (integrationEvent.WasExpired
            || string.IsNullOrWhiteSpace(integrationEvent.ListingTitle)
            || WhoIsTold(integrationEvent) is not (var member, var audience))
        {
            yield break;
        }

        var values = Values();
        values["listingTitle"] = integrationEvent.ListingTitle;
        values["listingId"] = integrationEvent.ListingId;

        yield return Trigger(
            UserId.From(member),
            audience,
            integrationEvent.CancelledAt,
            values,
            subjectType: "reservation",
            subjectId: integrationEvent.ReservationId.ToString());
    }

    /// <summary>The side that did not end it, and the audience whose rule words it for them.</summary>
    private static (Guid Member, string Audience)? WhoIsTold(ReservationCancelledIntegrationEvent integrationEvent)
    {
        if (integrationEvent.SellerClosed)
        {
            return (integrationEvent.BuyerUserId, "buyer-seller-closed");
        }

        if (integrationEvent.CancelledBy == integrationEvent.BuyerUserId)
        {
            return integrationEvent.SellerUserId is { } seller ? (seller, "seller") : null;
        }

        return integrationEvent.CancelledBy is not null ? (integrationEvent.BuyerUserId, "buyer") : null;
    }
}
