namespace Diaspora.Modules.Financial.Contracts.V1.Responses;

/// <summary>Whom somebody paid, or who paid them, so that the two can find each other.</summary>
public sealed record PaymentPartyResponse
{
    /// <summary>The member. Null when it is an organization.</summary>
    public Guid? UserId { get; init; }

    /// <summary>The organization. Null when it is a member.</summary>
    public Guid? OrganizationId { get; init; }

    public required string Name { get; init; }

    /// <summary>Whether their account is gone. Nobody can write to them then.</summary>
    public required bool IsErased { get; init; }
}
