using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Marketplace;

/// <summary>
/// An offer ended without a deal (22 Dec 2026).
/// <para>
/// <b>Three of those endings are news to somebody.</b> The buyer took it back, and the seller may have been about to
/// answer it. The item sold to somebody else, or the seller closed their account, and the buyer would go on waiting
/// for an answer that cannot come any more.
/// </para>
/// <para>
/// <b>The others tell nobody, on purpose, as before.</b> A seller who says no, or who takes back an offer they had
/// answered, and an offer that ran out of time: each is on the buyer's own list of offers, and a message for every
/// refusal would make bargaining feel like being turned down in public. The contract is published for all of them,
/// so the choice is made here and in one place.
/// </para>
/// </summary>
public sealed class MarketplaceOfferRejectedConsumer : ModuleEventConsumer<OfferRejectedIntegrationEvent>
{
    public MarketplaceOfferRejectedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "Marketplace";

    protected override IEnumerable<NotificationTrigger> Translate(OfferRejectedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // One about a listing that has been deleted since, or published before the contract named it, cannot say
        // what it was for.
        if (string.IsNullOrWhiteSpace(integrationEvent.ListingTitle)
            || WhoIsTold(integrationEvent) is not (var member, var audience))
        {
            yield break;
        }

        var values = Values();
        values["listingTitle"] = integrationEvent.ListingTitle;
        values["listingId"] = integrationEvent.ListingId;

        // On the offer and not on the listing: one buyer's two offers on a thing are two pieces of news.
        yield return Trigger(
            UserId.From(member),
            audience,
            integrationEvent.SettledAt,
            values,
            subjectType: "offer",
            subjectId: integrationEvent.OfferId.ToString());
    }

    /// <summary>The side that did not end it, and the audience whose rule words it for them.</summary>
    private static (Guid Member, string Audience)? WhoIsTold(OfferRejectedIntegrationEvent integrationEvent)
    {
        if (!string.Equals(integrationEvent.Status, "Withdrawn", StringComparison.Ordinal))
        {
            return null;
        }

        if (integrationEvent.SellerClosed)
        {
            return (integrationEvent.BuyerUserId, "buyer-seller-closed");
        }

        if (integrationEvent.ItemSold)
        {
            return (integrationEvent.BuyerUserId, "buyer-item-sold");
        }

        return integrationEvent.SettledBy == integrationEvent.BuyerUserId
            && integrationEvent.SellerUserId is { } seller
                ? (seller, "seller")
                : null;
    }
}
