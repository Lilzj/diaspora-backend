namespace Diaspora.Modules.Financial.Contracts.V1.Requests;

/// <summary>
/// Pay another member for something they offer, from your wallet into theirs. Who gets the money is not asked: it is
/// whoever offers it.
/// </summary>
public sealed record PayDirectlyRequest
{
    /// <summary><c>MarketplaceListing</c> or <c>HousingListing</c>.</summary>
    public required string SubjectType { get; init; }

    public required Guid SubjectId { get; init; }

    /// <summary>The price that you were shown, in major units. The payment is refused when it costs something else now.</summary>
    public required decimal Amount { get; init; }

    public required string Currency { get; init; }

    /// <summary>The same key pays once, however often it is sent.</summary>
    public required string IdempotencyKey { get; init; }
}
