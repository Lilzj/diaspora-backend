using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.Marketplace.V1.Events;

/// <summary>
/// A hold ended without a sale — cancelled by a party, or lapsed.
/// <para>
/// <b>The stock has already gone back on the shelf by the time this is delivered.</b> That is the
/// point of publishing it: a discovery consumer showing "reserved" needs telling that the item is
/// buyable again, and a buyer who saved the listing wants to know it is back.
/// </para>
/// <para>
/// <see cref="WasExpired"/> separates the two endings because they say different things about the
/// people involved. A cancellation is somebody's decision; an expiry is nobody's, and holding it
/// against a seller's cancellation rate would penalise them for a buyer who never turned up.
/// </para>
/// <para>
/// <b>The last three fields are for the message to the side that did not call it off</b> (22 Dec 2026). The first
/// two are null on one published before that.
/// </para>
/// </summary>
public sealed record ReservationCancelledIntegrationEvent : IntegrationEvent
{
    public required Guid ReservationId { get; init; }

    public required Guid ListingId { get; init; }

    public required Guid SellerId { get; init; }

    public required Guid BuyerUserId { get; init; }

    public required int Quantity { get; init; }

    /// <summary>Units available again after the release.</summary>
    public required int RemainingQuantity { get; init; }

    /// <summary>True when the clock ended it, false when a person did.</summary>
    public required bool WasExpired { get; init; }

    /// <summary>Who called it off. Null on an expiry.</summary>
    public Guid? CancelledBy { get; init; }

    public string? Reason { get; init; }

    public required DateTimeOffset CancelledAt { get; init; }

    /// <summary>
    /// The seller's own account. <see cref="SellerId"/> is their seller profile, which is not somebody a message
    /// can be sent to.
    /// </summary>
    public Guid? SellerUserId { get; init; }

    /// <summary>What the listing is called.</summary>
    public string? ListingTitle { get; init; }

    /// <summary>
    /// True when it ended because the seller closed their account, and not on a decision about this buyer.
    /// </summary>
    public bool SellerClosed { get; init; }
}
