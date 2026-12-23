namespace Diaspora.Modules.CommunityLife.Contracts.V1.Requests;

/// <summary>Make a private link that invites one person into an organization.</summary>
public sealed record CreateInvitationLinkRequest
{
    /// <summary>
    /// What to call it on the administrators' list, usually who it is for. Optional, up to 100 characters,
    /// and never shown to whoever opens the link.
    /// </summary>
    public string? Label { get; init; }
}
