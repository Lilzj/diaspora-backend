using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.CommunityLife.V1.Events;

/// <summary>
/// Somebody joined an organization.
/// <para>
/// <b>Carries the member's identifier and no more about them.</b> Membership of a religious or
/// political association is sensitive information in several of the countries this platform's
/// members come from, and a contract that also carried a name and a photograph would put it on
/// every consumer's queue whether that consumer needed it or not.
/// </para>
/// <para>
/// <see cref="IsMembershipPublic"/> travels with the event so a consumer knows whether it may
/// render the fact at all. It is false until the organization opens its member list, so a consumer
/// that ignores it publishes what nobody agreed to.
/// </para>
/// </summary>
public sealed record OrganizationMemberJoinedIntegrationEvent : IntegrationEvent
{
    public required Guid MembershipId { get; init; }

    public required Guid OrganizationId { get; init; }

    public required Guid MemberUserId { get; init; }

    /// <summary>The role granted on admission, as its name. Almost always <c>Member</c>.</summary>
    public required string Role { get; init; }

    /// <summary>
    /// Whether an administrator brought them back after a removal — 22 Dec 2026.
    /// <para>
    /// They asked for nothing and accepted nothing, and they are not new. A consumer that greets a
    /// newcomer, or tells somebody their request was approved, has to leave them out. False on
    /// events published before it existed, when nobody could be brought back.
    /// </para>
    /// </summary>
    public bool WasRestored { get; init; }

    /// <summary>Whether the organization publishes who belongs. See the summary.</summary>
    public required bool IsMembershipPublic { get; init; }

    /// <summary>The size after the join. What a growth consumer counts without a second call.</summary>
    public required int MemberCount { get; init; }

    public required DateTimeOffset JoinedAt { get; init; }

    /// <summary>
    /// The member who owns the organization — B13.1. Until 22 Dec 2026, whoever had created it.
    /// <para>
    /// <b>One person, and that is the whole point.</b> The obvious reading of "tell the
    /// organization somebody joined" is a fan-out across its leadership, which for a body with
    /// forty thousand members is a message volume nothing downstream can bound. Naming the owner
    /// turns an unbounded audience into a single addressable member, and leaves any wider fan-out
    /// to the module that owns membership.
    /// </para>
    /// <para>
    /// <see cref="IsMembershipPublic"/> still governs what may be rendered. An administrator
    /// learning who joined their own organization is not publication.
    /// </para>
    /// <para>Null on events published before B13.1, and null when the organization has no owner.</para>
    /// </summary>
    public Guid? OrganizerUserId { get; init; }

    /// <summary>
    /// Whether they had asked to join, and the organization said yes — 24 Dec 2026.
    /// <para>
    /// Apart from somebody brought back, everybody else let themselves in: they created it, joined one that is
    /// open to anybody, or accepted an invitation. A consumer that tells somebody their request was approved
    /// has to leave those out. False on events published before it existed.
    /// </para>
    /// </summary>
    public bool WasApproved { get; init; }

    /// <summary>
    /// What the organization is called — 24 Dec 2026. Null on events published before it existed.
    /// <para>
    /// For what the member reads in their own inbox. Together with who they are it says where somebody
    /// belongs, so it does not go into anything a locked phone shows.
    /// </para>
    /// </summary>
    public string? OrganizationName { get; init; }
}
