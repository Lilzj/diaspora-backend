namespace Diaspora.Modules.Financial.Extensibility.Refunds;

/// <summary>
/// What is left of the money that somebody gave or paid, once what went back to them is taken off (1 Jan 2027).
/// <para>
/// For a module that pays somebody a share of it. It asks how much is left rather than adding up the refunds it was
/// told of, because word of a refund can come late, twice, or out of order, and what is left is the same each time.
/// </para>
/// </summary>
public interface IPaymentRemainders
{
    /// <summary>
    /// What is left of each of these gifts and purchases, by their own ids. One that no payment was made for is not in
    /// the answer.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, PaymentRemainder>> ForAsync(
        IReadOnlyCollection<Guid> giftsAndPurchases, CancellationToken cancellationToken = default);

    /// <summary>What is left of a payment. Null when it was for something other than a gift or a purchase.</summary>
    Task<PaymentRemainder?> ForPaymentAsync(Guid paymentIntentId, CancellationToken cancellationToken = default);
}

/// <summary>How much of one payment is still here.</summary>
/// <param name="PaidFor">The gift or the purchase that it was for.</param>
/// <param name="LeftMinorUnits">What was taken, less what has gone back.</param>
/// <param name="ReturnedMinorUnits">What has gone back so far.</param>
/// <param name="RefundUnderWay">
/// The provider was asked for a refund and has not answered, so some of what is left may be on its way back.
/// </param>
public sealed record PaymentRemainder(
    Guid PaidFor,
    long LeftMinorUnits,
    long ReturnedMinorUnits,
    string Currency,
    int Exponent,
    bool RefundUnderWay);
