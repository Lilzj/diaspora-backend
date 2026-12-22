namespace Diaspora.Modules.CommunityLife.Contracts.V1.Requests;

/// <summary>Turn an organization down.</summary>
public sealed record DeclineOwnershipRequest
{
    /// <summary>Why, if they want to say. Its owners read it.</summary>
    public string? Reason { get; init; }
}
