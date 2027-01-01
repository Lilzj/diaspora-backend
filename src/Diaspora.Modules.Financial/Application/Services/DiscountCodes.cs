using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Promotions;
using Diaspora.Modules.Financial.Domain.Purchases;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Financial.Application.Services;

/// <summary>
/// What a discount code does for somebody, and what becomes of it with the order it is on.
/// <para>
/// <b>An order takes one use of a code, and gives it back when it closes unpaid</b> (1 Jan 2027). Somebody whose card
/// was declined had lost their code, and the last use of a limited one had gone to somebody who never paid. Until then
/// the use is on that order and on no other. An order whose money is returned later keeps it: it was paid for.
/// </para>
/// <para>Whoever calls saves.</para>
/// </summary>
public sealed class DiscountCodes
{
    private readonly IPromotionRepository _promotions;
    private readonly IPromotionRedemptionRepository _redemptions;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public DiscountCodes(
        IPromotionRepository promotions,
        IPromotionRedemptionRepository redemptions,
        IGuidGenerator guids,
        IClock clock)
    {
        _promotions = promotions;
        _redemptions = redemptions;
        _guids = guids;
        _clock = clock;
    }

    public Task<Promotion?> FindAsync(string code, CancellationToken cancellationToken) =>
        _promotions.FindByCodeAsync(code, cancellationToken);

    /// <summary>Why a code does nothing for somebody, or null when it works.</summary>
    public async Task<string?> RefusalAsync(
        Promotion promotion,
        Money price,
        string? productCode,
        string? countryCode,
        Guid memberId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(promotion);

        var now = _clock.UtcNow;
        var used = await _redemptions.CountForSubjectAsync(promotion.Id, memberId, cancellationToken);
        var refusal = promotion.Evaluate(price, productCode, countryCode, used, now);

        if (refusal != FinancialErrorCodes.PromotionAlreadyRedeemed)
        {
            return refusal;
        }

        // What is on an order of theirs that waits for its payment is not used yet. Called off, it comes back.
        var unpaid = await _redemptions.CountUnpaidForSubjectAsync(promotion.Id, memberId, cancellationToken);

        return promotion.Evaluate(price, productCode, countryCode, used - unpaid, now)
            ?? FinancialErrorCodes.PromotionOnAnotherOrder;
    }

    /// <summary>Takes one use of a code for an order.</summary>
    public void Use(Promotion promotion, MonetizationPurchase purchase, Money discount)
    {
        ArgumentNullException.ThrowIfNull(promotion);
        ArgumentNullException.ThrowIfNull(purchase);

        var now = _clock.UtcNow;

        _redemptions.Add(PromotionRedemption.Record(
            PromotionRedemptionId.From(_guids.NewSequentialGuid()),
            promotion.Id,
            promotion.Code,
            purchase.BuyerUserId,
            discount,
            now,
            purchase.Id,
            purchase.ProductCode,
            purchase.CountryCode));

        promotion.RecordRedemption(now);
        _promotions.Update(promotion);

        purchase.AttachPromotion(promotion.Id, promotion.Code);
    }

    /// <summary>Gives back the use that an order took which closed unpaid.</summary>
    public async Task GiveBackAsync(MonetizationPurchase purchase, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(purchase);

        if (purchase.PromotionId is not { } used
            || await _redemptions.FindForPurchaseAsync(purchase.Id, cancellationToken) is not { } redemption)
        {
            return;
        }

        _redemptions.Remove(redemption);

        if (await _promotions.FindAsync(used, cancellationToken) is { } promotion)
        {
            promotion.GiveBack(_clock.UtcNow);
            _promotions.Update(promotion);
        }
    }
}
