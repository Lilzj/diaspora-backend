using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.CommunityLife.V1.Events;

/// <summary>
/// Somebody has asked to join an organization, addressed to one of the people who can answer
/// (22 Dec 2026). One is published for each of them.
/// <para>
/// <b>Only Notifications may consume it, and it does not say who asked.</b> Asking to join a mosque, a
/// union or a support group says something about a person, and nobody has let them in yet. Whoever runs
/// the organization reads the name on its own list of requests. An architecture test holds every
/// contract here with a <c>RecipientUserId</c> to the first half of that.
/// </para>
/// </summary>
public sealed record OrganizationRequestWaitingIntegrationEvent : IntegrationEvent
{
    public required Guid OrganizationId { get; init; }

    public required string OrganizationName { get; init; }

    /// <summary>The administrator or owner being told.</summary>
    public required Guid RecipientUserId { get; init; }

    /// <summary>How many people are waiting for an answer, the one who has just asked included.</summary>
    public required int WaitingCount { get; init; }

    /// <summary>
    /// Whether this is news: nobody was waiting until now, and it is not somebody asking again who has only
    /// just taken a request back.
    /// </summary>
    public required bool IsFirst { get; init; }

    public required DateTimeOffset RequestedAt { get; init; }
}
