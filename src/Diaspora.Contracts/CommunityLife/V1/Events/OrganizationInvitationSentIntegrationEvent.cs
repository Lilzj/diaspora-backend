using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.CommunityLife.V1.Events;

/// <summary>
/// An organization invited somebody to join it, addressed to the person invited (22 Dec 2026).
/// <para>
/// <b>Only Notifications may consume it.</b> They have agreed to nothing, so to anybody else it would
/// be an affiliation they never chose. See <see cref="OrganizationRequestWaitingIntegrationEvent"/>.
/// </para>
/// </summary>
public sealed record OrganizationInvitationSentIntegrationEvent : IntegrationEvent
{
    public required Guid OrganizationId { get; init; }

    public required string OrganizationName { get; init; }

    /// <summary>The person invited.</summary>
    public required Guid RecipientUserId { get; init; }

    /// <summary>The role they would have if they accept, as its name.</summary>
    public required string Role { get; init; }

    public required DateTimeOffset InvitedAt { get; init; }
}
