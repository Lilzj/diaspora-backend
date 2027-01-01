namespace Diaspora.Modules.Financial.Contracts.V1.Requests;

/// <summary>Give back what another member paid you, out of your wallet into theirs.</summary>
public sealed record GiveBackPaymentRequest
{
    /// <summary>How much, in major units. All that is left of the payment when it is not given.</summary>
    public decimal? Amount { get; init; }

    /// <summary>What you would like to say about it. Whoever paid reads it.</summary>
    public string? Note { get; init; }

    /// <summary>The same key gives back once, however often it is sent.</summary>
    public required Guid IdempotencyKey { get; init; }
}
