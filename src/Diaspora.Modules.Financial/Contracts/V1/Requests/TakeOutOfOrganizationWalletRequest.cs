namespace Diaspora.Modules.Financial.Contracts.V1.Requests;

/// <summary>Move money from an organization's wallet into your own.</summary>
public sealed record TakeOutOfOrganizationWalletRequest
{
    /// <summary>How much, in major units.</summary>
    public required decimal Amount { get; init; }

    public required string Currency { get; init; }

    /// <summary>The same key moves it once, however often it is sent.</summary>
    public required Guid IdempotencyKey { get; init; }
}
