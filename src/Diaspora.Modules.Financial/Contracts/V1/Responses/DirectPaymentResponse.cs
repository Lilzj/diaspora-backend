namespace Diaspora.Modules.Financial.Contracts.V1.Responses;

/// <summary>A payment from one member to another, as either of them sees it.</summary>
public sealed record DirectPaymentResponse
{
    public required PaymentIntentResponse Payment { get; init; }

    /// <summary>
    /// The other of the two: who was paid, for whoever paid, and the other way round. Null when their name cannot be told,
    /// as when their account waits to be deleted.
    /// </summary>
    public PaymentPartyResponse? OtherParty { get; init; }

    /// <summary>
    /// The last time that whoever paid asked for their money back, or null when they never did. What staff wrote to them
    /// about it is left out for whoever was paid.
    /// </summary>
    public RefundRequestResponse? RefundRequest { get; init; }
}
