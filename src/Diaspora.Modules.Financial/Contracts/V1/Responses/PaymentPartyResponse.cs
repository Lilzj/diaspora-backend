namespace Diaspora.Modules.Financial.Contracts.V1.Responses;

/// <summary>Whom somebody paid, or who paid them, so that the two can find each other.</summary>
public sealed record PaymentPartyResponse
{
    public required Guid UserId { get; init; }

    public required string Name { get; init; }

    /// <summary>Whether their account is gone. Nobody can write to them then.</summary>
    public required bool IsErased { get; init; }
}
