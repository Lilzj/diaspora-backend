namespace Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

/// <summary>A private link that invites one person into an organization, as its administrators see it.</summary>
public sealed record InvitationLinkResponse
{
    public required Guid LinkId { get; init; }

    public required Guid OrganizationId { get; init; }

    /// <summary>What the administrator who made it called it. Null when they called it nothing.</summary>
    public string? Label { get; init; }

    /// <summary>
    /// The secret that opens the invitation. Answered once, to whoever made the link, and null ever after:
    /// it is not stored, so a link that was lost is cancelled and another one made.
    /// <para>
    /// The app puts it into <c>/open/community-life/invitation?code=</c> on this host, the page that opens
    /// the app.
    /// </para>
    /// </summary>
    public string? Code { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Who made it. Null for somebody who cannot be named, and to whoever has just made one.</summary>
    public string? CreatedByName { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>When it was cancelled. Null in every other answer, because the list holds only open links.</summary>
    public DateTimeOffset? CancelledAt { get; init; }
}
