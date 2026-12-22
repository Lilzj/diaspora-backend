using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.CommunityLife.V1.Events;

/// <summary>
/// A member was given a bigger role in an organization, addressed to that member (22 Dec 2026).
/// <para>
/// <b>Never published for a smaller one.</b> Being stood down is for the organization to say. Nor for the
/// role of owner, which nobody has without having said yes to it.
/// </para>
/// <para>
/// <b>Only Notifications may consume it.</b> See
/// <see cref="OrganizationRequestWaitingIntegrationEvent"/>.
/// </para>
/// </summary>
public sealed record OrganizationRoleRaisedIntegrationEvent : IntegrationEvent
{
    public required Guid OrganizationId { get; init; }

    public required string OrganizationName { get; init; }

    /// <summary>The member whose role it is.</summary>
    public required Guid RecipientUserId { get; init; }

    /// <summary>The role they have now, as its name.</summary>
    public required string Role { get; init; }

    public required DateTimeOffset RaisedAt { get; init; }
}
