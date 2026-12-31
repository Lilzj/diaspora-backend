namespace Diaspora.Modules.Financial.Contracts.V1.Requests;

/// <summary>
/// Take the money.
/// <para>
/// The amount is optional: omitting it captures everything authorised, which is the common case.
/// Capturing less is for a deposit, which is worth as much as arrives. Anything that is bought is
/// handed over whole and is paid for whole. Capturing more is refused by the aggregate.
/// </para>
/// </summary>
public sealed record CapturePaymentRequest
{
    /// <summary>Major units. Null captures the full authorised amount.</summary>
    public decimal? Amount { get; init; }
}
