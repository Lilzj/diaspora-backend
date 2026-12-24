using Diaspora.Modules.Financial.Application.EventHandlers;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.Placements;
using Diaspora.Modules.Financial.Domain.Purchases;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Financial.Application.Services;

/// <summary>
/// What a payment means for the placement it was for, and what the end of a placement means for a payment that is still
/// on its way (24 Dec 2026).
/// <para>
/// <b>A placement starts once it is paid for and its day has come, and it ends with what it promotes.</b> The payment
/// and the end are told by different things and in any order: the provider, the buyer, whoever owns the subject, a
/// sweep. Every one of them comes through here, so that the placement and the money agree whichever comes first.
/// </para>
/// <para>
/// <b>Nothing here gives money back.</b> What is owed is put before staff, who decide.
/// </para>
/// <para>Whoever calls saves.</para>
/// </summary>
public sealed class PlacementSettlement
{
    private readonly IMonetizationPurchaseRepository _purchases;
    private readonly IPlacementRepository _placements;
    private readonly IPlacementSchedule _schedule;
    private readonly IPlacementFacts _facts;
    private readonly IPaymentIntentRepository _payments;
    private readonly IRefundRequestRepository _refundRequests;
    private readonly FinancialIntegrationEventRelay _relay;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public PlacementSettlement(
        IMonetizationPurchaseRepository purchases,
        IPlacementRepository placements,
        IPlacementSchedule schedule,
        IPlacementFacts facts,
        IPaymentIntentRepository payments,
        IRefundRequestRepository refundRequests,
        FinancialIntegrationEventRelay relay,
        IGuidGenerator guids,
        IClock clock)
    {
        _purchases = purchases;
        _placements = placements;
        _schedule = schedule;
        _facts = facts;
        _payments = payments;
        _refundRequests = refundRequests;
        _relay = relay;
        _guids = guids;
        _clock = clock;
    }

    /// <summary>The money for a purchase has arrived. It buys the placement, or more days of one.</summary>
    public async Task PaidAsync(
        PaymentIntentId payment, TransactionId? transaction, CancellationToken cancellationToken)
    {
        // Loaded before the question is asked, because somebody can be calling the placement off at this moment. If they
        // are done by the time of the question, the answer says so. If not, the save fails: the purchase has changed.
        var purchase = await _purchases.FindByPaymentIntentAsync(payment, cancellationToken);

        if (await _purchases.IsTooLateAsync(payment, cancellationToken))
        {
            await AskForRefundAsync(payment, cancellationToken);
            return;
        }

        if (purchase is not { Status: PurchaseStatus.Pending })
        {
            return;
        }

        var now = _clock.UtcNow;

        purchase.Complete(now, transaction);
        _purchases.Update(purchase);

        if (purchase.PlacementId is not { } bought
            || await _placements.FindAsync(bought, cancellationToken) is not { } placement)
        {
            return;
        }

        // A renewal extends the window that exists; a first purchase starts a new one. The two are told apart by a
        // field on the purchase rather than by inspecting the placement's state, because a placement that has already
        // lapsed is a perfectly ordinary thing to renew.
        if (purchase.RenewalDays is { } days)
        {
            placement.Extend(days, now);
        }
        else if (placement.IsDue(now))
        {
            placement.Activate(now);
        }

        _placements.Update(placement);
    }

    /// <summary>The payment for a purchase will never arrive. <paramref name="failed"/> when the provider said so.</summary>
    public async Task NotPaidAsync(PaymentIntentId payment, bool failed, CancellationToken cancellationToken)
    {
        if (await _purchases.FindByPaymentIntentAsync(payment, cancellationToken) is { } purchase)
        {
            await NotPaidAsync(purchase, failed, cancellationToken);
        }
    }

    /// <summary>Closes a purchase whose payment will never arrive, and the placement that waited for it.</summary>
    public async Task NotPaidAsync(MonetizationPurchase purchase, bool failed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(purchase);

        if (purchase.Status != PurchaseStatus.Pending)
        {
            return;
        }

        var now = _clock.UtcNow;

        if (failed)
        {
            purchase.Fail("The payment did not go through.", now);
        }
        else
        {
            purchase.Cancel(now);
        }

        _purchases.Update(purchase);

        if (await HeldUpByAsync(purchase, cancellationToken) is { } placement)
        {
            placement.Cancel("It was not paid for.", now);
            _placements.Update(placement);
        }
    }

    /// <summary>
    /// Closes the purchases whose payment was over before anything closed the two together (24 Dec 2026).
    /// </summary>
    /// <returns>How many it closed.</returns>
    public async Task<int> CloseAbandonedAsync(int take, CancellationToken cancellationToken)
    {
        var abandoned = await _purchases.ListAbandonedAsync(take, cancellationToken);

        foreach (var purchase in abandoned)
        {
            var payment = await _payments.FindAsync(purchase.PaymentIntentId!, cancellationToken);

            await NotPaidAsync(purchase, payment?.Status == PaymentIntentStatus.Failed, cancellationToken);
        }

        return abandoned.Count;
    }

    /// <summary>All the money for a purchase has gone back, so what it bought ends.</summary>
    public async Task ReturnedAsync(PaymentIntentId payment, CancellationToken cancellationToken)
    {
        var purchase = await _purchases.FindByPaymentIntentAsync(payment, cancellationToken);

        if (purchase is not { Status: PurchaseStatus.Completed })
        {
            return;
        }

        var now = _clock.UtcNow;

        purchase.MarkRefunded(now);
        _purchases.Update(purchase);

        if (await HeldUpByAsync(purchase, cancellationToken) is { } placement)
        {
            await CloseUnpaidAsync([placement], now, cancellationToken);
            placement.MarkRefunded(now);
            _placements.Update(placement);
        }
    }

    /// <summary>Starts a placement that was paused before its first day, if it is paid for and its day has come.</summary>
    public async Task StartIfDueAsync(Placement placement, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(placement);

        var now = _clock.UtcNow;

        if (placement.IsDue(now) && await _facts.IsPaidForAsync(placement.Id, cancellationToken: cancellationToken))
        {
            placement.Activate(now);
        }
    }

    /// <summary>Ends a placement for its buyer, who is not asked for money for it any more.</summary>
    public async Task CancelAsync(Placement placement, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(placement);

        var now = _clock.UtcNow;

        await CloseUnpaidAsync([placement], now, cancellationToken);
        placement.Cancel(reason, now);
        _placements.Update(placement);
    }

    /// <summary>
    /// Ends every placement over a subject that has gone, whatever state it is in, and closes what is still unpaid. One
    /// that has used up its days has run out, and was not cut short.
    /// </summary>
    /// <returns>How many placements and unpaid purchases it closed.</returns>
    public async Task<int> RetireAsync(
        SubjectReference subject, string reason, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var placements = await _schedule.ListRenewableForSubjectAsync(subject, cancellationToken);
        var closed = await CloseUnpaidAsync(placements, now, cancellationToken);

        foreach (var placement in placements.Where(placement => placement.Status != PlacementStatus.Expired))
        {
            if (placement.HasLapsed(now))
            {
                placement.Expire(now);
            }
            else
            {
                placement.Cancel(reason, now);
            }

            _placements.Update(placement);
            closed++;
        }

        return closed;
    }

    /// <summary>
    /// The placement that nothing holds up without this purchase. More days that were not paid for, or whose money went
    /// back, leave it as it is, and so does another purchase that was paid.
    /// </summary>
    private async Task<Placement?> HeldUpByAsync(
        MonetizationPurchase purchase, CancellationToken cancellationToken) =>
        purchase.RenewalDays is not null
            || purchase.PlacementId is not { } placement
            || await _facts.IsPaidForAsync(placement, besides: purchase.Id, cancellationToken)
            ? null
            : await _placements.FindAsync(placement, cancellationToken);

    private async Task<int> CloseUnpaidAsync(
        IEnumerable<Placement> placements, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var unpaid = await _purchases.ListUnpaidAsync(
            [.. placements.Select(placement => placement.Id)], cancellationToken);

        foreach (var purchase in unpaid)
        {
            purchase.Cancel(now);
            _purchases.Update(purchase);
        }

        return unpaid.Count;
    }

    /// <summary>
    /// Puts money that arrived for something that had ended before staff, who can return it.
    /// <para>
    /// The purchase stays closed: nothing was delivered, and whoever earns from a purchase must not earn from this one.
    /// </para>
    /// </summary>
    private async Task AskForRefundAsync(PaymentIntentId payment, CancellationToken cancellationToken)
    {
        if (await _payments.FindAsync(payment, cancellationToken) is not { } taken
            || taken.RefundableRemaining.IsZero
            || await _refundRequests.FindOpenAsync(payment, cancellationToken) is not null)
        {
            return;
        }

        var request = RefundRequest.Raise(
            RefundRequestId.From(_guids.NewSequentialGuid()),
            payment,
            taken.PayerUserId,
            taken.RefundableRemaining,
            RefundReason.NotDelivered,
            "Raised by the platform. The payment arrived after the promotion it was for had ended.",
            _clock.UtcNow);

        _refundRequests.Add(request);

        await _relay.PublishAsync(request, isDecision: false, cancellationToken);
    }
}
