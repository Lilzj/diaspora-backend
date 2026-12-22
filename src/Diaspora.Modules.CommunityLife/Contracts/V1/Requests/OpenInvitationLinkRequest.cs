namespace Diaspora.Modules.CommunityLife.Contracts.V1.Requests;

/// <summary>Open an invitation link somebody was sent.</summary>
public sealed record OpenInvitationLinkRequest
{
    /// <summary>The code from the link. In the body and never in the address, which servers write down.</summary>
    public required string Code { get; init; }
}
