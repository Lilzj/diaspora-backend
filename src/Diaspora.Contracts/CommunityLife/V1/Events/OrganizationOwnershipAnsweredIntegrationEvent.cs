using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.CommunityLife.V1.Events;

/// <summary>
/// A member who was asked to take an organization over has answered, addressed to the owner who asked
/// (22 Dec 2026).
/// <para>
/// <b>It does not carry why they said no.</b> That is on the offer, where it goes when either of them
/// deletes their account.
/// </para>
/// <para>
/// <b>Only Notifications may consume it.</b> See
/// <see cref="OrganizationRequestWaitingIntegrationEvent"/>.
/// </para>
/// </summary>
public sealed record OrganizationOwnershipAnsweredIntegrationEvent : IntegrationEvent
{
    public required Guid OrganizationId { get; init; }

    public required string OrganizationName { get; init; }

    /// <summary>The owner who asked. If the answer was yes, they are now an administrator.</summary>
    public required Guid RecipientUserId { get; init; }

    public required bool Accepted { get; init; }

    public required DateTimeOffset AnsweredAt { get; init; }
}
