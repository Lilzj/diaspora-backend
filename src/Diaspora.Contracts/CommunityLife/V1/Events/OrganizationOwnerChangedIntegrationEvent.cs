using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.CommunityLife.V1.Events;

/// <summary>
/// An owner of an organization stood down, and this is who owns it now.
/// <para>
/// <b>For a consumer that keeps its own note of whose an organization is.</b> The other organization
/// contracts name the owner too, but one that has been handed on may not be published again for
/// months, and until it was, that note would go on naming the person who handed it on.
/// </para>
/// <para>
/// It says nothing about who stood down or what they are now, which is the organization's own
/// business. Where there were several owners it may name the same person as before.
/// </para>
/// </summary>
public sealed record OrganizationOwnerChangedIntegrationEvent : IntegrationEvent
{
    public required Guid OrganizationId { get; init; }

    /// <summary>
    /// The member who owns it now, who is always known: nothing is published when nobody is left.
    /// </summary>
    public required Guid OwnerUserId { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }
}
