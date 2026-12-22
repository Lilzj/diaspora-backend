namespace Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

/// <summary>
/// An offer to hand an organization over, as its owners and the member who was asked read it.
/// </summary>
public sealed record OwnershipOfferResponse
{
    public required Guid OfferId { get; init; }

    public required Guid OrganizationId { get; init; }

    /// <summary>
    /// Here because the member who was asked may not be able to open the organization's page: a draft is
    /// closed to everybody but its administrators.
    /// </summary>
    public required string OrganizationName { get; init; }

    /// <summary>
    /// <c>Offered</c> while it can be answered, then <c>Declined</c> or <c>Expired</c>.
    /// </summary>
    public required string Status { get; init; }

    /// <summary>Whether the caller is the member who was asked, and so the one who can answer.</summary>
    public required bool IsForYou { get; init; }

    /// <summary>The owner who asked. Null for somebody who cannot be named.</summary>
    public string? OfferedByName { get; init; }

    /// <summary>The member who was asked. Null for somebody who cannot be named.</summary>
    public string? OfferedToName { get; init; }

    /// <summary>What the owner wrote to them.</summary>
    public string? Message { get; init; }

    /// <summary>Why they said no, if they said.</summary>
    public string? DeclineReason { get; init; }

    public required DateTimeOffset OfferedAt { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>When they said no. Null until then.</summary>
    public DateTimeOffset? AnsweredAt { get; init; }
}
