namespace Diaspora.Modules.CommunityLife.Domain.Enums;

/// <summary>Where an offer to hand an organization over has got to.</summary>
public enum OwnershipOfferStatus
{
    /// <summary>Waiting for the member who was asked.</summary>
    Offered = 0,

    /// <summary>They said yes, and the organization is theirs.</summary>
    Accepted = 1,

    /// <summary>They said no. Nothing has changed.</summary>
    Declined = 2,

    /// <summary>An owner took it back before it was answered.</summary>
    Withdrawn = 3,

    /// <summary>Nobody answered in time.</summary>
    Expired = 4
}
