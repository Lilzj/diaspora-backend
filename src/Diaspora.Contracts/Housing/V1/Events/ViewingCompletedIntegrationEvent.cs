using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.Housing.V1.Events;

/// <summary>
/// A property visit finished, one way or another.
/// <para>
/// <b><see cref="WasNoShow"/> is why cancellation and completion share one contract.</b> A pattern
/// of arranged viewings nobody attended is the earliest fraud signal this platform has: it is what
/// an advance-fee rental scam looks like from the outside, and a consumer building a risk model
/// needs the misses as much as the hits.
/// </para>
/// <para>
/// <b>The last five fields are for the message to the side that did not call it off</b> (22 Dec 2026). They are
/// filled in when the outcome is Cancelled, and the first four are null on one published before that.
/// </para>
/// </summary>
public sealed record ViewingCompletedIntegrationEvent : IntegrationEvent
{
    public required Guid ViewingId { get; init; }

    public required Guid ListingId { get; init; }

    public required Guid LandlordId { get; init; }

    public required Guid SeekerUserId { get; init; }

    /// <summary>Completed, NoShow, Cancelled or Expired.</summary>
    public required string Outcome { get; init; }

    public required bool WasNoShow { get; init; }

    /// <summary>On a no-show, which party failed to appear. Null otherwise.</summary>
    public bool? LandlordFailedToAttend { get; init; }

    public required DateTimeOffset CompletedAt { get; init; }

    /// <summary>
    /// The landlord's own account. <see cref="LandlordId"/> is their landlord profile, which is not somebody a
    /// message can be sent to.
    /// </summary>
    public Guid? LandlordUserId { get; init; }

    /// <summary>
    /// Whoever called it off: the seeker, or the landlord's account. Null when neither did, as when the landlord
    /// closed their account.
    /// </summary>
    public Guid? CancelledBy { get; init; }

    /// <summary>What the home is called.</summary>
    public string? ListingTitle { get; init; }

    /// <summary>
    /// The time the two of them had agreed. Null when they never agreed one: what ended was a request still
    /// waiting for an answer.
    /// </summary>
    public DateTimeOffset? ScheduledFor { get; init; }

    /// <summary>
    /// True when it ended because the landlord closed their account, and not on a decision about this seeker.
    /// </summary>
    public bool LandlordClosed { get; init; }
}
