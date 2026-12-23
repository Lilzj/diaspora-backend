using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.Housing.V1.Events;

/// <summary>
/// A reservation ended without anybody moving in.
/// <para>
/// One contract for cancellation, refusal and expiry, because every consumer treats them
/// identically: the units are back and the property is available again. <see cref="Outcome"/>
/// preserves which it was for anybody who does care.
/// </para>
/// <para>
/// <b>The last three fields are for the message to the side that did not end it</b> (22 Dec 2026). The first two
/// are null on one published before that.
/// </para>
/// </summary>
public sealed record ReservationCancelledIntegrationEvent : IntegrationEvent
{
    public required Guid ReservationId { get; init; }

    public required Guid ListingId { get; init; }

    public required Guid LandlordId { get; init; }

    public required Guid SeekerUserId { get; init; }

    public required int Units { get; init; }

    /// <summary>What is available again after the release.</summary>
    public required int RemainingUnits { get; init; }

    /// <summary>Cancelled, Declined or Expired.</summary>
    public required string Outcome { get; init; }

    /// <summary>Who ended it. Null on an expiry, which the sweep recorded.</summary>
    public Guid? CancelledBy { get; init; }

    public string? Reason { get; init; }

    public required DateTimeOffset CancelledAt { get; init; }

    /// <summary>
    /// The landlord's own account. <see cref="LandlordId"/> is their landlord profile, which is not somebody a
    /// message can be sent to.
    /// </summary>
    public Guid? LandlordUserId { get; init; }

    /// <summary>What the home is called.</summary>
    public string? ListingTitle { get; init; }

    /// <summary>
    /// True when it ended because the landlord closed their account, and not on a decision about this seeker.
    /// </summary>
    public bool LandlordClosed { get; init; }
}
