namespace Diaspora.Modules.CommunityLife.Contracts.V1.Requests;

/// <summary>Approve or refuse a membership request.</summary>
public sealed record DecideMembershipRequest
{
    public required bool Approve { get; init; }

    /// <summary>
    /// Why, on a refusal. Kept with the request, and given to the person who asked only when
    /// <see cref="ShareReason"/> says so.
    /// </summary>
    public string? Reason { get; init; }

    /// <summary>
    /// Whether the person who asked is told the reason, as the organization's own words (22 Dec 2026).
    /// They are told that they were declined either way.
    /// <para>
    /// <b>No, when it is left out.</b> An app from before this told whoever was writing that the reason
    /// would not be sent, so a reason that arrives without this stays with the organization.
    /// </para>
    /// </summary>
    public bool ShareReason { get; init; }
}
