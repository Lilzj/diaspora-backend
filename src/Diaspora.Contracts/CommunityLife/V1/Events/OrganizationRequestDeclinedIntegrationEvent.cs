using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.CommunityLife.V1.Events;

/// <summary>
/// An organization declined somebody's request to join, addressed to the person who asked
/// (22 Dec 2026).
/// <para>
/// <b>Only Notifications may consume it.</b> That somebody was turned away is between them and the
/// organization. See <see cref="OrganizationRequestWaitingIntegrationEvent"/>.
/// </para>
/// </summary>
public sealed record OrganizationRequestDeclinedIntegrationEvent : IntegrationEvent
{
    public required Guid OrganizationId { get; init; }

    public required string OrganizationName { get; init; }

    /// <summary>The person who asked.</summary>
    public required Guid RecipientUserId { get; init; }

    /// <summary>
    /// Why, in the organization's own words, and only when whoever wrote them knew they would be sent.
    /// Null for any other reason, which stays with the organization.
    /// </summary>
    public string? Reason { get; init; }

    public required DateTimeOffset DeclinedAt { get; init; }
}
