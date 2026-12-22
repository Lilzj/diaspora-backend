namespace Diaspora.Modules.CommunityLife.Contracts.V1.Requests;

/// <summary>Ask a member to take an organization over.</summary>
public sealed record OfferOwnershipRequest
{
    /// <summary>Which of its members, by their membership.</summary>
    public required Guid MembershipId { get; init; }

    /// <summary>What to say to them. They read it with the offer.</summary>
    public string? Message { get; init; }
}
