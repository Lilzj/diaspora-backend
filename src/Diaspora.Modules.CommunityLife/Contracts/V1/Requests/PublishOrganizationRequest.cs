namespace Diaspora.Modules.CommunityLife.Contracts.V1.Requests;

/// <summary>Publish an organization.</summary>
public sealed record PublishOrganizationRequest
{
    /// <summary>
    /// Submit for review instead of publishing outright. For a deployment that moderates
    /// organizations before they appear; the shipped default does not.
    /// </summary>
    public bool SubmitForReview { get; init; }

    /// <summary>
    /// Who can find it from now on: <c>Public</c>, <c>MembersOnly</c>, <c>Unlisted</c>, or <c>Private</c> for
    /// its members and the people it invites. Public when left out.
    /// <para>
    /// Say it here, because a draft cannot hold the answer: every draft is private. Submitting for review
    /// keeps none either, so say it when the page is published.
    /// </para>
    /// </summary>
    public string? Visibility { get; init; }
}
