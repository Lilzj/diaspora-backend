using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.Purchases;
using Diaspora.Modules.Financial.Extensibility.Refunds;
using Diaspora.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Financial.Persistence;

/// <summary>Reads what is left of payments straight from the payments, in a fixed number of queries.</summary>
internal sealed class PaymentRemainders : IPaymentRemainders
{
    private readonly DiasporaDbContext _dbContext;

    public PaymentRemainders(DiasporaDbContext dbContext) => _dbContext = dbContext;

    private IQueryable<Donation> Gifts => _dbContext.Set<Donation>().AsNoTracking();

    private IQueryable<MonetizationPurchase> Purchases => _dbContext.Set<MonetizationPurchase>().AsNoTracking();

    public async Task<IReadOnlyDictionary<Guid, PaymentRemainder>> ForAsync(
        IReadOnlyCollection<Guid> giftsAndPurchases, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(giftsAndPurchases);

        var gifts = giftsAndPurchases.Distinct().Select(DonationId.From).ToList();
        var purchases = giftsAndPurchases.Distinct().Select(MonetizationPurchaseId.From).ToList();

        return await ReadAsync(
            Gifts.Where(gift => gifts.Contains(gift.Id)),
            Purchases.Where(purchase => purchases.Contains(purchase.Id)),
            cancellationToken);
    }

    public async Task<PaymentRemainder?> ForPaymentAsync(
        Guid paymentIntentId, CancellationToken cancellationToken = default)
    {
        var payment = PaymentIntentId.From(paymentIntentId);

        var found = await ReadAsync(
            Gifts.Where(gift => gift.PaymentIntentId == payment),
            Purchases.Where(purchase => purchase.PaymentIntentId == payment),
            cancellationToken);

        return found.Values.SingleOrDefault();
    }

    private async Task<Dictionary<Guid, PaymentRemainder>> ReadAsync(
        IQueryable<Donation> gifts, IQueryable<MonetizationPurchase> purchases, CancellationToken cancellationToken)
    {
        var given = await gifts
            .Where(gift => gift.PaymentIntentId != null)
            .Select(gift => new { gift.Id, Payment = gift.PaymentIntentId! })
            .ToListAsync(cancellationToken);
        var bought = await purchases
            .Where(purchase => purchase.PaymentIntentId != null)
            .Select(purchase => new { purchase.Id, Payment = purchase.PaymentIntentId! })
            .ToListAsync(cancellationToken);

        var paidFor = given.Select(gift => (Id: gift.Id.Value, gift.Payment))
            .Concat(bought.Select(purchase => (Id: purchase.Id.Value, purchase.Payment)))
            .ToList();
        var wanted = paidFor.Select(one => one.Payment).Distinct().ToList();

        var payments = wanted.Count == 0
            ? []
            : await _dbContext.Set<PaymentIntent>().AsNoTracking()
                .Where(payment => wanted.Contains(payment.Id))
                .Select(payment => new
                {
                    payment.Id,
                    payment.CapturedMinorUnits,
                    payment.RefundedMinorUnits,
                    payment.Currency,
                    payment.Exponent,
                    UnderWay = payment.Refunds.Any(refund => refund.Status == RefundStatus.Pending)
                })
                .ToDictionaryAsync(payment => payment.Id, cancellationToken);

        return paidFor
            .Where(one => payments.ContainsKey(one.Payment))
            .Select(one => (one.Id, Payment: payments[one.Payment]))
            .ToDictionary(
                one => one.Id,
                one => new PaymentRemainder(
                    one.Id,
                    one.Payment.CapturedMinorUnits - one.Payment.RefundedMinorUnits,
                    one.Payment.RefundedMinorUnits,
                    one.Payment.Currency,
                    one.Payment.Exponent,
                    one.Payment.UnderWay));
    }
}
