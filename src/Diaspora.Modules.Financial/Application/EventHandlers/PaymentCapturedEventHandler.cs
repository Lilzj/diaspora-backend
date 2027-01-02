using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Events;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.Purchases;
using Diaspora.Modules.Financial.Domain.Subscriptions;
using Diaspora.Modules.Financial.Domain.Transactions;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Financial.Application.EventHandlers;

/// <summary>
/// Everything that happens when money actually arrives.
/// <para>
/// <b>One handler, doing two jobs, and that is deliberate rather than untidy.</b> The platform's
/// <c>DSP1002</c> rule refuses two handlers settling one domain event in one module, for a reason
/// worth restating: two subscriptions on one fact run in an order nobody declared, and the first one
/// to throw silently cancels the second. Capture is the single most consequential fact this module
/// produces, so it gets one handler and an explicit order.
/// </para>
/// <para>
/// <b>The order matters and is stated here rather than being emergent.</b> Downstream state is
/// settled first — the purchase completes, the placement activates, the donation is receipted, the
/// fund's totals move — and only then is the capture announced. A consumer told about a capture
/// before the placement it paid for exists would read a subject with nothing in force over it.
/// </para>
/// <para>
/// <b>This runs inside the capturing transaction.</b> A domain event handler is inline and may read
/// uncommitted state from the same unit of work, which is exactly what makes "the placement is
/// active by the time anybody is told" true rather than hopeful.
/// </para>
/// </summary>
public sealed class PaymentCapturedEventHandler : DomainEventHandler<PaymentCapturedDomainEvent>
{
    private readonly Services.PlacementSettlement _settlement;
    private readonly IDonationRepository _donations;
    private readonly IDonationCauseRepository _causes;
    private readonly ICampaignRepository _campaigns;
    private readonly ICommunityContributionRepository _contributions;
    private readonly IContributionFundRepository _funds;
    private readonly IMonetizationPurchaseRepository _purchases;
    private readonly ISubscriptionRepository _subscriptions;
    private readonly IPaymentIntentRepository _intents;
    private readonly Services.UndeliveredPayments _undelivered;
    private readonly IFinancialTransactionRepository _transactions;
    private readonly FinancialIntegrationEventRelay _relay;
    private readonly Services.FinancialIdentityService _identities;
    private readonly Services.PaymentParties _parties;
    private readonly IClock _clock;

    public PaymentCapturedEventHandler(
        Services.PlacementSettlement settlement,
        IDonationRepository donations,
        IDonationCauseRepository causes,
        ICampaignRepository campaigns,
        ICommunityContributionRepository contributions,
        IContributionFundRepository funds,
        IMonetizationPurchaseRepository purchases,
        ISubscriptionRepository subscriptions,
        IPaymentIntentRepository intents,
        Services.UndeliveredPayments undelivered,
        IFinancialTransactionRepository transactions,
        FinancialIntegrationEventRelay relay,
        Services.FinancialIdentityService identities,
        Services.PaymentParties parties,
        IClock clock)
    {
        _settlement = settlement;
        _donations = donations;
        _causes = causes;
        _campaigns = campaigns;
        _contributions = contributions;
        _funds = funds;
        _purchases = purchases;
        _subscriptions = subscriptions;
        _intents = intents;
        _undelivered = undelivered;
        _transactions = transactions;
        _relay = relay;
        _identities = identities;
        _parties = parties;
        _clock = clock;
    }

    protected override async Task HandleAsync(
        PaymentCapturedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        var intentId = domainEvent.PaymentIntentId;
        var now = _clock.UtcNow;

        // Resolved once and handed down, rather than looked up three times for the same fact.
        var transactionId = await CaptureTransactionAsync(intentId, cancellationToken);

        // The placement was created scheduled at purchase time precisely so that its payment puts it in force. One
        // activated at purchase is one somebody keeps when the payment later fails.
        await _settlement.PaidAsync(intentId, transactionId, cancellationToken);
        await SettleDonationAsync(intentId, transactionId, now, cancellationToken);
        await SettleContributionAsync(intentId, now, cancellationToken);

        if (domainEvent.EndedBefore && !await IsNeededAsync(domainEvent, cancellationToken))
        {
            await ReturnAsync(intentId, cancellationToken);
        }

        await _relay.PublishAsync(domainEvent, cancellationToken);
        await AnnounceDepositAsync(domainEvent, cancellationToken);

        if (domainEvent.Purpose == Domain.Enums.PaymentPurpose.DirectPayment)
        {
            await _relay.PublishDirectPaymentAsync(domainEvent, cancellationToken);
        }

        if (domainEvent.Payee is { OwnerType: FinancialAccountType.Organization } organization)
        {
            await _parties.TellOrganizationAsync(
                organization.OwnerId,
                new Services.OrganizationMoneyNews(
                    OrganizationWalletNoticeKinds.Received,
                    intentId.Value,
                    Money.FromMinorUnits(domainEvent.AmountMinorUnits, domainEvent.Currency, domainEvent.Exponent),
                    domainEvent.Description,
                    domainEvent.CapturedAt,
                    domainEvent.PayerUserId)
                {
                    PaymentIntentId = intentId.Value
                },
                cancellationToken);
        }
    }

    /// <summary>
    /// Whether anything has a use for money that came after its payment had ended (1 Jan 2027). A deposit is in its payer's
    /// own balance, a gift is still to be given, and a subscription that goes on has been paid for. A purchase that is over
    /// has put its money before staff itself.
    /// </summary>
    private async Task<bool> IsNeededAsync(
        PaymentCapturedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        var intentId = domainEvent.PaymentIntentId;

        return domainEvent.Purpose == Domain.Enums.PaymentPurpose.Deposit
            || await _purchases.FindByPaymentIntentAsync(intentId, cancellationToken) is not null
            || await _donations.FindByPaymentIntentAsync(intentId, cancellationToken) is not null
            || await _contributions.FindByPaymentIntentAsync(intentId, cancellationToken) is not null
            || await _subscriptions.FindByLastPaymentIntentAsync(intentId, cancellationToken) is { GrantsAccess: true };
    }

    private async Task ReturnAsync(PaymentIntentId intentId, CancellationToken cancellationToken)
    {
        if (await _intents.FindAsync(intentId, cancellationToken) is { } taken)
        {
            await _undelivered.AskForRefundAsync(
                taken, "The money came after this payment had ended, and nothing was waiting for it.", cancellationToken);
        }
    }

    /// <summary>
    /// The ledger transaction this capture posted.
    /// <para>
    /// <b>Resolved by the reference the posting itself writes</b> — <c>capture:{intentId}</c>, set in
    /// <c>PaymentProcessor.PostCaptureAsync</c> — because the transaction does not exist at the
    /// moment the capture event is raised. <c>PaymentIntent.Capture</c> raises it and the posting
    /// happens after, so the event cannot carry an identity that has not been minted yet, and
    /// reordering the two would post ledger entries for a capture the aggregate has not accepted.
    /// </para>
    /// <para>
    /// <b>What this replaces was fabricated.</b> The donation path recorded
    /// <c>TransactionId.From(intentId.Value)</c> — the payment intent's own guid, wearing a
    /// transaction's type. The ledger mints its identity from <c>NewSequentialGuid()</c>, so that
    /// value never matched a row in <c>financial_transactions</c>, and the comment above it claimed
    /// it was what let support walk from a receipt to the ledger entries. It was a reference to
    /// nothing. Not member-facing — no response contract carries it — which is why it survived.
    /// </para>
    /// <para>
    /// Null is a real answer: a capture whose posting failed is refused upstream, but a purchase can
    /// also complete with no capture at all.
    /// </para>
    /// </summary>
    private async Task<TransactionId?> CaptureTransactionAsync(
        PaymentIntentId intentId, CancellationToken cancellationToken)
    {
        var transaction = await _transactions.FindByReferenceAsync(
            $"capture:{intentId.Value:N}", cancellationToken);

        return transaction?.Id;
    }

    /// <summary>
    /// Announces a top-up as well as the capture behind it.
    /// <para>
    /// Both facts are true and a consumer wanting one should not have to infer it from a subject type
    /// it has no business reading. B13 sends a top-up receipt off the deposit event and a payment
    /// receipt off the capture — and sending the wrong one tells a member they have been charged.
    /// </para>
    /// </summary>
    private async Task AnnounceDepositAsync(
        PaymentCapturedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        if (domainEvent.Purpose != Domain.Enums.PaymentPurpose.Deposit)
        {
            return;
        }

        var wallet = await _identities.PrimaryWalletAsync(
            domainEvent.AccountId, domainEvent.Currency, cancellationToken);

        if (wallet is null)
        {
            return;
        }

        await _relay.PublishDepositAsync(
            domainEvent, wallet.Id.Value, domainEvent.MethodKind.ToString(), cancellationToken);
    }

    private async Task SettleDonationAsync(
        PaymentIntentId intentId,
        TransactionId? transactionId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var donation = await _donations.FindByPaymentIntentAsync(intentId, cancellationToken);

        if (donation is null || donation.Status == Domain.Enums.GivingStatus.Completed)
        {
            return;
        }

        // The donation's own transaction is the capture's, and this now records the one the ledger
        // actually minted rather than the payment intent's guid wearing a transaction's type. See
        // `CaptureTransactionAsync`. Null only where no posting was found, which the aggregate
        // refuses rather than storing a reference to nothing.
        if (transactionId is { } settled)
        {
            donation.Complete(settled, now);
            _donations.Update(donation);
        }

        if (donation.CauseId is not { } causeId)
        {
            return;
        }

        var cause = await _causes.FindAsync(causeId, cancellationToken);

        if (cause is null)
        {
            return;
        }

        cause.RecordDonation(donation.Amount, now);
        _causes.Update(cause);

        await EvaluateMilestonesAsync(cause, now, cancellationToken);
    }

    /// <summary>
    /// Stamps any campaign milestone this donation has just carried the cause past.
    /// <para>
    /// <b>Inside this handler rather than in a second one, and the rule is the platform's.</b>
    /// <c>DSP1002</c> refuses two handlers settling one domain event in one module: two subscriptions
    /// on one fact run in an order nobody declared, and the first to throw silently cancels the
    /// second. Milestones are read straight off the cause's new total, which is why this runs after
    /// <c>RecordDonation</c> and not before.
    /// </para>
    /// <para>
    /// <b>Only campaigns have milestones, and most causes are not campaigns.</b> A cause created by
    /// staff has no campaign behind it and the lookup returns nothing, which costs one indexed read
    /// on a code that is uniquely indexed.
    /// </para>
    /// </summary>
    private async Task EvaluateMilestonesAsync(
        DonationCause cause, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var campaign = await _campaigns.FindByCauseCodeAsync(cause.Code, cancellationToken);

        if (campaign is null || campaign.Milestones.Count == 0)
        {
            return;
        }

        if (campaign.EvaluateMilestones(cause.RaisedMinorUnits, now).Count > 0)
        {
            _campaigns.Update(campaign);
        }
    }

    private async Task SettleContributionAsync(
        PaymentIntentId intentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var contribution = await _contributions.FindByPaymentIntentAsync(intentId, cancellationToken);

        if (contribution is null || contribution.Status == Domain.Enums.GivingStatus.Completed)
        {
            return;
        }

        contribution.Complete(now, TransactionId.From(intentId.Value));
        _contributions.Update(contribution);

        var fund = await _funds.FindAsync(contribution.FundId, cancellationToken);

        if (fund is null)
        {
            return;
        }

        fund.RecordContribution(contribution.Amount, now);
        _funds.Update(fund);
    }
}
