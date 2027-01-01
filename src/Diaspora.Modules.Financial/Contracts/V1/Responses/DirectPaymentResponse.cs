namespace Diaspora.Modules.Financial.Contracts.V1.Responses;

/// <summary>A payment from one member to another, as either of them sees it.</summary>
public sealed record DirectPaymentResponse
{
    public required PaymentIntentResponse Payment { get; init; }

    /// <summary>
    /// The last time that whoever paid asked for their money back, or null when they never did. What staff wrote to them
    /// about it is left out for whoever was paid.
    /// </summary>
    public RefundRequestResponse? RefundRequest { get; init; }
}
