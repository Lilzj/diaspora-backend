using System.Globalization;
using Diaspora.Modules.Creator.Domain.Earnings;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Creator.Domain.Repositories;
using Diaspora.Modules.Financial.Extensibility.Refunds;

namespace Diaspora.Modules.Creator.Application.Earnings;

/// <summary>
/// Takes a creator's share back together with the payment it came from (the owner, 1 Jan 2027).
/// <para>
/// <b>Asked twice, and both are needed.</b> When a refund is made, so that the creator sees it; and before an earning is
/// paid out, because word of a refund can be late and a payout cannot be taken back.
/// </para>
/// <para>Whoever calls saves.</para>
/// </summary>
public sealed class CreatorEarningReturns
{
    private readonly ICreatorEarningRepository _earnings;
    private readonly IPaymentRemainders _payments;

    public CreatorEarningReturns(ICreatorEarningRepository earnings, IPaymentRemainders payments)
    {
        _earnings = earnings;
        _payments = payments;
    }

    /// <summary>Some of a payment went back. Says whether that changed what anybody earned.</summary>
    public async Task<bool> RefundedAsync(Guid paymentIntentId, CancellationToken cancellationToken = default)
    {
        if (await _payments.ForPaymentAsync(paymentIntentId, cancellationToken) is not { } payment)
        {
            return false;
        }

        var earning = await _earnings.FindBySourceAsync(
            [CreatorEarningReference.ForGift(payment.PaidFor), CreatorEarningReference.ForPurchase(payment.PaidFor)],
            cancellationToken);

        return earning is not null && TakeBack(earning, payment);
    }

    /// <summary>
    /// Brings earnings up to date with their payments, and answers those that can be paid out now. One whose payment may
    /// be on its way back waits until the provider has said so.
    /// </summary>
    public async Task<IReadOnlyList<CreatorEarning>> PayableAsync(
        IReadOnlyCollection<CreatorEarning> earnings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(earnings);

        var payments = await _payments.ForAsync(
            [.. earnings.Select(PaidFor).OfType<Guid>()], cancellationToken);
        var payable = new List<CreatorEarning>();

        foreach (var earning in earnings)
        {
            if (PaidFor(earning) is { } paidFor && payments.TryGetValue(paidFor, out var payment))
            {
                if (payment.RefundUnderWay)
                {
                    continue;
                }

                TakeBack(earning, payment);
            }

            if (earning.State == CreatorEarningState.Pending)
            {
                payable.Add(earning);
            }
        }

        return payable;
    }

    private static Guid? PaidFor(CreatorEarning earning) => CreatorEarningReference.PaidFor(earning.SourceReference);

    private static bool TakeBack(CreatorEarning earning, PaymentRemainder payment) =>
        earning.TakeBack(
            payment.LeftMinorUnits,
            payment.LeftMinorUnits <= 0
                ? "The person who paid got their money back."
                : $"The person who paid got {Words(payment)} back.");

    private static string Words(PaymentRemainder payment)
    {
        var returned = payment.ReturnedMinorUnits / (decimal)Math.Pow(10, payment.Exponent);

        return $"{returned.ToString($"N{payment.Exponent}", CultureInfo.InvariantCulture)} {payment.Currency}";
    }
}
