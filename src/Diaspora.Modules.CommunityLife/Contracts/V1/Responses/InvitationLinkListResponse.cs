namespace Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

/// <summary>
/// The invitation links of an organization that somebody could still open, newest first. All of them: an
/// organization can make only so many in a day, and none lasts longer than a week.
/// </summary>
public sealed record InvitationLinkListResponse
{
    public required IReadOnlyList<InvitationLinkResponse> Items { get; init; }
}
