using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.CommunityLife.V1.Events;

/// <summary>
/// An organization left discovery: archived by its owners, suspended by a moderator, or made private or
/// unlisted by the people who run it.
/// <para>
/// One contract for all of them, with <see cref="CurrentState"/> telling them apart, because every consumer
/// does the same thing with each: remove it from the index. Splitting them would make each consumer
/// subscribe three times to run one code path.
/// </para>
/// </summary>
public sealed record OrganizationArchivedIntegrationEvent : IntegrationEvent
{
    public required Guid OrganizationId { get; init; }

    public required string Slug { get; init; }

    /// <summary>
    /// The state it moved to, <c>Archived</c> or <c>Suspended</c>; or, for one that is still live, who can
    /// reach it now, <c>Private</c> or <c>Unlisted</c>.
    /// </summary>
    public required string CurrentState { get; init; }

    /// <summary>Whether a moderator did it, as opposed to the organization's own owners.</summary>
    public required bool IsModerationAction { get; init; }

    public string? Reason { get; init; }

    public required DateTimeOffset ArchivedAt { get; init; }

    /// <summary>
    /// The member who owns the organization — B13.1. Until 22 Dec 2026, whoever had created it.
    /// <para>
    /// <b>The recipient for the suspension half of this contract.</b> A body removed from the
    /// directory by a moderator has to be told by the platform, and
    /// <see cref="IsModerationAction"/> is what separates that from its own owners archiving it.
    /// </para>
    /// <para>
    /// One named person, not the committee. Community Life models membership as a
    /// separate aggregate and a fan-out across it is a decision for the module that owns it —
    /// which is why this contract carries a person and not an audience.
    /// </para>
    /// <para>Null on events published before B13.1, and null when the organization has no owner.</para>
    /// </summary>
    public Guid? OrganizerUserId { get; init; }
}
