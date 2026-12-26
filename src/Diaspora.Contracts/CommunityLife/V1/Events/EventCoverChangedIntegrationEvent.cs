using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.CommunityLife.V1.Events;

/// <summary>
/// A picture of an event that anybody can find came or went, and this is what the event is shown with now —
/// 24 Dec 2026. It can be the picture that it was shown with before.
/// <para>
/// <b>Not an <see cref="EventUpdatedIntegrationEvent"/>, although it is an edit.</b> That one starts whatever people
/// have set up for when an event changes, and nobody asked to be told of a new picture.
/// </para>
/// <para>
/// <b>And more than a <see cref="CommunityLifeMediaAttachedIntegrationEvent"/>.</b> That one is said of every picture
/// that is added and of none that is taken away, and two of them can arrive the wrong way round.
/// </para>
/// </summary>
public sealed record EventCoverChangedIntegrationEvent : IntegrationEvent
{
    public required Guid CommunityEventId { get; init; }

    /// <summary>
    /// What the event is shown with now: its cover, or the first picture of its gallery when it has no cover. Null
    /// when it has neither. A B5 asset identifier, never a URL. ADR-005.
    /// </summary>
    public Guid? CoverMediaId { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }
}
