using Diaspora.Modules.Financial.Application.Mapping;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.Placements;
using Diaspora.Modules.Financial.Domain.Purchases;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.Services;

/// <summary>
/// An order that is sent again is the order it was (1 Jan 2027).
/// <para>
/// Somebody whose connection was lost presses again, and the client sends the key it sent before. They were told that
/// there is such a record already, and could not go on to pay for what they had ordered.
/// </para>
/// <para>
/// <b>Whatever has become of it since.</b> One that was paid for answers as paid for, and one that closed unpaid as
/// closed. A new order takes a new key. One that cost nothing opened no payment, and the key is kept with the payment,
/// so that one is not recognised.
/// </para>
/// </summary>
public sealed class RepeatedOrders
{
    private readonly IPaymentIntentRepository _payments;
    private readonly IMonetizationPurchaseRepository _purchases;
    private readonly IPlacementRepository _placements;
    private readonly CurrencyCatalog _currencies;
    private readonly IClock _clock;

    public RepeatedOrders(
        IPaymentIntentRepository payments,
        IMonetizationPurchaseRepository purchases,
        IPlacementRepository placements,
        CurrencyCatalog currencies,
        IClock clock)
    {
        _payments = payments;
        _purchases = purchases;
        _placements = placements;
        _currencies = currencies;
        _clock = clock;
    }

    /// <summary>The order that was made with a key before, a refusal when that was another order, or null.</summary>
    /// <param name="buyer">Whose key it is. The same key can be somebody else's as well.</param>
    /// <param name="key">What the client sent, if it sent one.</param>
    /// <param name="isSameOrder">Whether an earlier purchase is what is being ordered now.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<Result<MonetizationPurchaseResponse>?> FindAsync(
        Guid buyer, string? key, Func<MonetizationPurchase, bool> isSameOrder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(isSameOrder);

        if (string.IsNullOrWhiteSpace(key)
            || await _payments.FindByIdempotencyKeyAsync(buyer, key, cancellationToken) is not { } payment)
        {
            return null;
        }

        var purchase = await _purchases.FindByPaymentIntentAsync(payment.Id, cancellationToken);

        if (purchase is null || !isSameOrder(purchase))
        {
            return Result.Failure<MonetizationPurchaseResponse>(Error.Conflict(
                FinancialErrorCodes.TransactionDuplicate, "That idempotency key was used for another order."));
        }

        var placement = purchase.PlacementId is { } bought
            ? await _placements.FindAsync(bought, cancellationToken)
            : null;
        var symbol = await _currencies.SymbolAsync(purchase.Currency, cancellationToken);

        return Result.Success(FinancialMapper.ToResponse(purchase, placement, payment, _clock.UtcNow, symbol));
    }
}
