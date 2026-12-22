using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.CommunityLife.V1.Events;

/// <summary>
/// An owner asked a member to take an organization over, addressed to that member (22 Dec 2026).
/// <para>
/// <b>Only Notifications may consume it.</b> See
/// <see cref="OrganizationRequestWaitingIntegrationEvent"/>.
/// </para>
/// </summary>
public sealed record OrganizationOwnershipOfferedIntegrationEvent : IntegrationEvent
{
    public required Guid OrganizationId { get; init; }

    public required string OrganizationName { get; init; }

    /// <summary>The member who was asked.</summary>
    public required Guid RecipientUserId { get; init; }

    /// <summary>When the offer runs out.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }

    public required DateTimeOffset OfferedAt { get; init; }
}
