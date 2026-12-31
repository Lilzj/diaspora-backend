using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Memberships;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.Purchases;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Extensibility.Gateways;
using Diaspora.Modules.Financial.Observability;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Services;

/// <summary>
/// Drives a payment intent through a gateway and writes what happened into the ledger.
/// <para>
/// <b>The gateway decides whether money moved; this decides what that means.</b> An adapter answers
/// with an outcome and a reference; the aggregate's state machine decides whether the transition is
/// legal, and the ledger records it. Keeping the two apart is why a provider cannot drive an intent
/// into a state the platform forbids, and why adding a provider changes nothing here.
/// </para>
/// <para>
/// <b>Capture posts the money and authorisation does not.</b> An authorisation reserves funds with
/// an issuer and can still fail; posting on authorisation would credit the platform for money it
/// might never receive. Everything downstream — a placement activating, a subscription starting, a
/// donation being receipted — hangs off capture for the same reason.
/// </para>
/// <para>
/// <b>An adapter that cannot authorise separately is handled rather than refused.</b> Several real
/// methods have no two-step flow at all: a bank transfer and a mobile-money push either happened or
/// did not. <c>SupportsSeparateAuthorization</c> is what lets those take the single-step route.
/// </para>
/// </summary>
public sealed class PaymentProcessor
{
    private readonly IPaymentGatewayRegistry _gateways;
    private readonly ILedgerPostingService _ledger;
    private readonly FinancialIdentityService _identities;
    private readonly IPaymentIntentRepository _intents;
    private readonly IMonetizationPurchaseRepository _purchases;
    private readonly MembershipPaymentTerms _memberships;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;
    private readonly ILogger<PaymentProcessor> _logger;

    public PaymentProcessor(
        IPaymentGatewayRegistry gateways,
        ILedgerPostingService ledger,
        FinancialIdentityService identities,
        IPaymentIntentRepository intents,
        IMonetizationPurchaseRepository purchases,
        MembershipPaymentTerms memberships,
        IGuidGenerator guids,
        IClock clock,
        ILogger<PaymentProcessor> logger)
    {
        _gateways = gateways;
        _ledger = ledger;
        _identities = identities;
        _intents = intents;
        _purchases = purchases;
        _memberships = memberships;
        _guids = guids;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Hands an intent to a gateway and records what came back.
    /// <para>
    /// Returns success for a challenge as well as for an authorisation: a 3-D Secure prompt is not a
    /// failure, and the client needs the payload rather than an error.
    /// </para>
    /// </summary>
    public async Task<Result<PaymentIntent>> AuthorizeAsync(
        PaymentIntent intent,
        string? clientContext = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);

        // **A deposit cannot be funded from the balance it credits.** Both legs would be the same
        // wallet: the member's balance debited and credited by the same amount, a transaction that
        // balances, posts cleanly, moves nothing and reads on a statement as though something
        // happened. Refused here rather than at one of the call sites, because every path that opens
        // a deposit goes through this method and only this one.
        if (intent.MethodKind == PaymentMethodKind.Wallet && intent.Purpose == PaymentPurpose.Deposit)
        {
            return Result.Failure<PaymentIntent>(Error.Validation(
                FinancialErrorCodes.PaymentMethodNotSupported,
                "Money cannot be added to a wallet from that same wallet. "
                + "Top up with a card, a bank transfer or mobile money."));
        }

        // A payment that is over refuses for itself. This is one that is still open, for something that has ended.
        if (!intent.IsTerminal && await _purchases.IsTooLateAsync(intent.Id, cancellationToken))
        {
            return Result.Failure<PaymentIntent>(TooLate());
        }

        // The same for a membership, whose price can have changed since the payment was started. Nothing has moved, so
        // the payment is left to run out and the member starts one for what is due now.
        if (!intent.IsTerminal && intent.Captured.IsZero)
        {
            var terms = await _memberships.CheckAsync(
                intent.Subject, intent.PayerUserId, intent.Amount, cancellationToken);

            if (terms.IsFailure)
            {
                return Result.Failure<PaymentIntent>(terms.Error);
            }
        }

        var gateway = _gateways.Resolve(intent.MethodKind, intent.Currency, intent.CountryCode);

        if (gateway is null)
        {
            return Result.Failure<PaymentIntent>(Error.ServiceUnavailable(
                FinancialErrorCodes.PaymentGatewayUnknown,
                $"Nothing here can take a {intent.MethodKind} payment in {intent.Currency}."));
        }

        var request = Request(intent, clientContext);
        var now = _clock.UtcNow;

        var result = gateway.SupportsSeparateAuthorization
            ? await gateway.AuthorizeAsync(request, cancellationToken)
            : await gateway.CaptureAsync(request, cancellationToken);

        switch (result.Outcome)
        {
            case GatewayOutcome.RequiresAction:
                intent.RequireAction(
                    _guids.NewSequentialGuid(),
                    result.NextActionPayload ?? string.Empty,
                    now,
                    gateway.Provider);
                break;

            case GatewayOutcome.Succeeded when gateway.SupportsSeparateAuthorization:
                intent.Authorize(
                    _guids.NewSequentialGuid(),
                    GatewayReference.Create(
                        gateway.Provider,
                        result.ExternalReference ?? intent.Id.Value.ToString(),
                        result.ExternalStatus),
                    now);
                break;

            case GatewayOutcome.Succeeded:
                // A one-step provider. Authorised and captured are the same moment, so the intent
                // goes straight to captured and the ledger is posted here rather than on a second
                // call somebody would have to remember to make.
                intent.Authorize(
                    _guids.NewSequentialGuid(),
                    GatewayReference.Create(
                        gateway.Provider,
                        result.ExternalReference ?? intent.Id.Value.ToString(),
                        result.ExternalStatus),
                    now);

                var captured = await CaptureAsync(intent, null, cancellationToken);

                return captured;

            default:
                intent.Fail(
                    _guids.NewSequentialGuid(),
                    result.FailureCode,
                    result.FailureMessage,
                    result.Outcome is GatewayOutcome.Retryable or GatewayOutcome.Unavailable,
                    now,
                    gateway.Provider);
                break;
        }

        _intents.Update(intent);

        return Result.Success(intent);
    }

    /// <summary>
    /// Takes the money and posts it.
    /// <para>
    /// <b>The ledger legs are the platform's clearing wallet debited and its revenue wallet
    /// credited.</b> Money arriving from outside has to have a counterparty inside or the ledger does
    /// not balance, and the clearing wallet is the only account on the platform allowed to run
    /// negative for exactly that reason.
    /// </para>
    /// </summary>
    public async Task<Result<PaymentIntent>> CaptureAsync(
        PaymentIntent intent, Money? amount = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);

        var gateway = _gateways.Find(intent.GatewayProvider ?? string.Empty)
            ?? _gateways.Resolve(intent.MethodKind, intent.Currency, intent.CountryCode);

        if (gateway is null)
        {
            return Result.Failure<PaymentIntent>(Error.ServiceUnavailable(
                FinancialErrorCodes.PaymentGatewayUnknown,
                "The adapter that took this payment is no longer registered."));
        }

        var toCapture = amount ?? intent.Amount;
        var now = _clock.UtcNow;

        // The provider does as it is asked, so what this payment allows is settled before it is.
        try
        {
            intent.EnsureCanCapture(toCapture);
        }
        catch (DomainException exception)
        {
            return Result.Failure<PaymentIntent>(Error.Conflict(exception.Code, exception.Message));
        }

        // Whatever is bought is handed over whole, so part of its price buys nothing. A deposit is as much as arrives.
        // The request is refused and the payment is not: the whole can be taken.
        if (toCapture != intent.Amount && intent.Purpose != PaymentPurpose.Deposit)
        {
            return Result.Failure<PaymentIntent>(MembershipPaymentTerms.IsForMembership(intent.Subject)
                ? Error.Conflict(
                    FinancialErrorCodes.MembershipAmountMismatch,
                    $"A membership is paid for in full, which is {intent.Amount}.")
                : Error.Conflict(
                    FinancialErrorCodes.PaymentTakenInFull,
                    $"This payment is taken in full, which is {intent.Amount}."));
        }

        // Whoever pays can be at the provider's page for a long time, and what they are paying for can end meanwhile.
        // A one-step provider has the money already, so there the capture is recorded and staff are asked to return it.
        if (gateway.SupportsSeparateAuthorization
            && await NoLongerWantedAsync(intent, cancellationToken) is { } reason)
        {
            return await CallOffAsync(gateway, intent, toCapture, reason, cancellationToken);
        }

        // **Asked before the money is taken, not after.**
        //
        // The capture used to call the gateway and then post, and a posting that could not be made
        // left the money captured with nothing crediting it. That is not hypothetical: every member
        // wallet on the deployment was provisioned and never activated, so a card deposit would have
        // charged the member and then failed on the credit leg. The gateway had the money and
        // nothing refunded it.
        //
        // Refusing here leaves the authorisation uncaptured, which expires on its own. A member who
        // cannot be credited is told so instead of being charged.
        var postable = await CanPostAsync(intent, toCapture, cancellationToken);

        if (postable.IsFailure)
        {
            return Result.Failure<PaymentIntent>(postable.Error);
        }

        // A one-step provider has already moved the money during authorisation; calling capture
        // again would take it twice.
        if (gateway.SupportsSeparateAuthorization)
        {
            var result = await gateway.CaptureAsync(
                Request(intent, null) with { Amount = toCapture }, cancellationToken);

            if (!result.Succeeded)
            {
                // **Give the money back before saying the payment failed.**
                //
                // A separate-authorisation provider is holding the member's funds: that is what an
                // authorisation is. Marking the intent `Failed` tells the member their payment did
                // not go through, and it does not tell the provider anything — so without this the
                // hold stayed until the provider's own authorisation lapsed, typically days later,
                // with the member's balance short and this platform believing the matter closed.
                //
                // `CancelAsync` has been on the gateway contract since the module shipped and had
                // no caller anywhere in it. Every adapter implements it.
                var released =
                    await ReleaseHoldAsync(gateway, intent, cancellationToken) == GatewayOutcome.Succeeded;

                FinancialTelemetry.CapturesRefused.Add(
                    1,
                    new KeyValuePair<string, object?>("provider", gateway.Provider),
                    new KeyValuePair<string, object?>("hold_released", released));

                if (!released)
                {
                    // The capture failed and the hold is still there. This is the one that needs a
                    // person: the member is short the money and nothing here will try again.
                    _logger.LogError(
                        "Capture refused for payment {PaymentIntentId} at {Provider} and the "
                        + "authorisation could not be voided. The member's funds are still held.",
                        intent.Id.Value,
                        gateway.Provider);
                }

                intent.Fail(
                    _guids.NewSequentialGuid(),
                    result.FailureCode,
                    result.FailureMessage,
                    result.Outcome is GatewayOutcome.Retryable or GatewayOutcome.Unavailable,
                    now,
                    gateway.Provider);

                _intents.Update(intent);

                return Result.Failure<PaymentIntent>(Error.Conflict(
                    FinancialErrorCodes.PaymentCaptureFailed,
                    result.FailureMessage ?? "The payment could not be taken."));
            }
        }

        intent.Capture(toCapture, now);

        var posted = await PostCaptureAsync(intent, toCapture, cancellationToken);

        if (posted.IsFailure)
        {
            return Result.Failure<PaymentIntent>(posted.Error);
        }

        _intents.Update(intent);

        return Result.Success(intent);
    }

    /// <summary>Why the money for a payment must not be taken any more, or null when it may be.</summary>
    private async Task<Error?> NoLongerWantedAsync(PaymentIntent intent, CancellationToken cancellationToken)
    {
        if (await _purchases.IsTooLateAsync(intent.Id, cancellationToken))
        {
            return TooLate();
        }

        var terms = await _memberships.CheckAsync(
            intent.Subject, intent.PayerUserId, intent.Amount, cancellationToken);

        return terms.IsSuccess
            ? null
            : Error.Conflict(terms.Error.Code, $"{terms.Error.Description} You have not been charged.");
    }

    /// <summary>
    /// Has the provider let go of the money for something that has ended, and calls the payment off.
    /// <para>
    /// <b>A provider that refuses does not hold the money.</b> It lapsed, nobody paid, or it was taken before and the
    /// save that wrote it down here was lost. The same capture under the same key tells these apart and takes nothing
    /// twice, so money that was taken is written down like any other, and staff are asked to return it.
    /// </para>
    /// <para>One that does not answer leaves the payment as it is, for somebody to look at.</para>
    /// </summary>
    private async Task<Result<PaymentIntent>> CallOffAsync(
        IPaymentGateway gateway,
        PaymentIntent intent,
        Money amount,
        Error reason,
        CancellationToken cancellationToken)
    {
        var outcome = await ReleaseHoldAsync(gateway, intent, cancellationToken);

        if (outcome == GatewayOutcome.Declined)
        {
            var taken = await gateway.CaptureAsync(
                Request(intent, null) with { Amount = amount }, cancellationToken);

            if (taken.Succeeded)
            {
                return await ConfirmCaptureAsync(intent, amount, cancellationToken: cancellationToken);
            }

            outcome = taken.Outcome;
        }

        if (outcome is not (GatewayOutcome.Succeeded or GatewayOutcome.Declined))
        {
            return Result.Failure<PaymentIntent>(Error.ServiceUnavailable(
                FinancialErrorCodes.PaymentGatewayUnavailable,
                "What this payment was for is no longer on offer. Its provider could not be reached to call it off."));
        }

        intent.Cancel(_clock.UtcNow);
        _intents.Update(intent);

        return Result.Failure<PaymentIntent>(reason);
    }

    private static Error TooLate() => Error.Conflict(
        FinancialErrorCodes.PlacementNotActive,
        "What this payment was for is no longer on offer. You have not been charged.");

    /// <summary>
    /// Applies a capture the provider has already confirmed, without asking it again.
    /// <para>
    /// <b>The webhook path, and the reason it is a separate method rather than a flag.</b> A callback
    /// says the money moved; calling <c>CaptureAsync</c> would call the gateway a second time to ask
    /// whether the money it has just told us about moved, which is at best a wasted round trip and at
    /// worst a second capture against a provider whose capture is not idempotent.
    /// </para>
    /// <para>
    /// The aggregate still decides. A callback for an intent that is already captured, already
    /// failed or never authorised is refused by the state machine exactly as a client call would be —
    /// which is what stops a provider driving an intent somewhere the platform forbids.
    /// </para>
    /// </summary>
    public async Task<Result<PaymentIntent>> ConfirmCaptureAsync(
        PaymentIntent intent,
        Money amount,
        GatewayReference? gateway = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(amount);

        intent.Capture(amount, _clock.UtcNow, gateway);

        var posted = await PostCaptureAsync(intent, amount, cancellationToken);

        if (posted.IsFailure)
        {
            return Result.Failure<PaymentIntent>(posted.Error);
        }

        _intents.Update(intent);

        return Result.Success(intent);
    }

    /// <summary>
    /// Applies a refund the provider has already made — a chargeback, a reversal, a refund raised in
    /// the provider's own dashboard — without asking it to refund again.
    /// </summary>
    public async Task<Result<PaymentIntent>> ConfirmRefundAsync(
        PaymentIntent intent,
        Money amount,
        RefundReason reason,
        string? externalReference = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(amount);

        var payee = await PayeeAsync(intent, amount.Currency, cancellationToken);

        var record = intent.Refund(
            _guids.NewSequentialGuid(),
            amount,
            reason,
            _clock.UtcNow,
            issuedByUserId: null,
            note: "Confirmed by the provider.",
            externalReference: externalReference,
            payeeUserId: payee);

        var posted = await PostRefundAsync(intent, record, cancellationToken);

        if (posted.IsFailure)
        {
            return Result.Failure<PaymentIntent>(posted.Error);
        }

        _intents.Update(intent);

        return Result.Success(intent);
    }

    /// <summary>
    /// Writes down a refund that the provider is about to be asked for, once nothing stands in its way. Nothing is
    /// sent and nothing is posted. See <see cref="RefundIssuer"/>, which saves it and asks.
    /// </summary>
    public async Task<Result<RefundRecord>> BeginRefundAsync(
        PaymentIntent intent,
        Money amount,
        RefundReason reason,
        Guid? issuedByUserId,
        string? note,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(amount);

        try
        {
            intent.EnsureCanRefund(amount);
        }
        catch (DomainException exception)
        {
            return Result.Failure<RefundRecord>(Error.Conflict(exception.Code, exception.Message));
        }

        var possible = await CanAskForRefundAsync(intent, amount, cancellationToken);

        if (possible.IsFailure)
        {
            return Result.Failure<RefundRecord>(possible.Error);
        }

        var record = intent.BeginRefund(
            _guids.NewSequentialGuid(), amount, reason, _clock.UtcNow, issuedByUserId, note);

        _intents.Update(intent);

        return Result.Success(record);
    }

    /// <summary>
    /// Whether there is somebody to ask for a refund, and whether it could be posted once they have made it.
    /// <para>
    /// A refund used to call the provider first and post second, so one the ledger then refused had already left
    /// (22 Dec 2026, PR 6). One whose provider is not here any more has nobody to send it.
    /// </para>
    /// </summary>
    public async Task<Result> CanAskForRefundAsync(
        PaymentIntent intent, Money amount, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(amount);

        return _gateways.Find(intent.GatewayProvider ?? string.Empty) is null
            ? Result.Failure(Error.ServiceUnavailable(
                FinancialErrorCodes.PaymentGatewayUnknown,
                "The provider that took this payment is not set up here any more, so it cannot give it back."))
            : await CanPostRefundAsync(intent, amount, cancellationToken);
    }

    /// <summary>
    /// Asks the provider for one refund, for its own sum and under its own key.
    /// <para>
    /// The key is made of what is written down, so asking again has the same one until the refund is written down as
    /// asked for anew. Never throws for a provider that cannot be reached: that is an answer nobody has.
    /// </para>
    /// </summary>
    public async Task<PaymentGatewayResult> AskForRefundAsync(
        PaymentIntent intent,
        RefundRecord refund,
        bool mayHaveHappened,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(refund);

        if (_gateways.Find(intent.GatewayProvider ?? string.Empty) is not { } gateway)
        {
            return PaymentGatewayResult.Unavailable("The provider that took this payment is not set up here any more.");
        }

        var request = Request(intent, null) with
        {
            Amount = AmountOf(intent, refund),
            RefundId = refund.RefundId,
            IdempotencyKey = $"{refund.RefundId:N}-{refund.IssuedAt.ToUnixTimeSeconds()}",
            MayHaveHappened = mayHaveHappened
        };

        try
        {
            return await gateway.RefundAsync(request, cancellationToken);
        }
#pragma warning disable CA1031 // Whatever went wrong, the refund may have been made. It is written down as waiting.
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            _logger.LogError(
                exception,
                "Asking {Provider} for refund {RefundId} of payment {PaymentIntentId} threw.",
                gateway.Provider,
                refund.RefundId,
                intent.Id.Value);

            return PaymentGatewayResult.Unavailable("The provider could not be reached.");
        }
    }

    /// <summary>Books a refund that was written down, now that its provider has made it.</summary>
    public async Task<Result<RefundRecord>> CompleteRefundAsync(
        PaymentIntent intent,
        RefundRecord refund,
        string? externalReference = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(refund);

        var payee = await PayeeAsync(intent, intent.Currency, cancellationToken);

        intent.CompleteRefund(refund.RefundId, _clock.UtcNow, externalReference, payee);

        var posted = await PostRefundAsync(intent, refund, cancellationToken);

        if (posted.IsFailure)
        {
            return Result.Failure<RefundRecord>(posted.Error);
        }

        _intents.Update(intent);

        return Result.Success(refund);
    }

    private static Money AmountOf(PaymentIntent intent, RefundRecord refund) =>
        Money.FromMinorUnits(refund.AmountMinorUnits, intent.Currency, intent.Exponent);

    /// <summary>
    /// Whether the capture could be posted, checked before the gateway is asked to take anything.
    /// <para>
    /// <b>Deliberately the domain ’s own questions rather than a copy of the ledger’s checks.</b>
    /// `CanCredit` and `CanDebit` are what the wallets answer; re-implementing the posting service’s
    /// private rules here would give two places that decide whether money may move, and they would
    /// drift. This is a pre-flight, not a second gate: the ledger still refuses on its own terms.
    /// </para>
    /// </summary>
    private async Task<Result> CanPostAsync(
        PaymentIntent intent, Money amount, CancellationToken cancellationToken)
    {
        var counterparty = await CounterpartyAsync(intent, amount.Currency, cancellationToken);

        if (counterparty.IsFailure)
        {
            return Result.Failure(counterparty.Error);
        }

        var funding = await FundingWalletAsync(intent, amount.Currency, cancellationToken);

        if (funding.IsFailure)
        {
            return Result.Failure(funding.Error);
        }

        if (!counterparty.Value.CanCredit(amount))
        {
            return Result.Failure(Error.Conflict(
                FinancialErrorCodes.WalletClosed,
                "That balance cannot receive money right now, so the payment was not taken."));
        }

        if (!funding.Value.CanDebit(amount))
        {
            return Result.Failure(Error.Conflict(
                FinancialErrorCodes.InsufficientFunds,
                "The funding balance cannot cover this, so the payment was not taken."));
        }

        return Result.Success();
    }

    /// <summary>
    /// Whether the refund could be posted, asked before the provider is.
    /// <para>
    /// <b>Three things can stand in the way, and staff are told which.</b> A purchase paid from a wallet goes back
    /// into that wallet, and once its owner has had their account deleted the wallet is closed. A deposit comes
    /// back out of the wallet it went into, which may be closed too, or frozen, or have been spent from. The
    /// provider would have sent the money in each case, and the books would say it never left.
    /// </para>
    /// <para>The ledger still refuses on its own terms, as it does behind <see cref="CanPostAsync"/>.</para>
    /// </summary>
    private async Task<Result> CanPostRefundAsync(
        PaymentIntent intent, Money amount, CancellationToken cancellationToken)
    {
        var counterparty = await CounterpartyAsync(intent, amount.Currency, cancellationToken);

        if (counterparty.IsFailure)
        {
            return Result.Failure(counterparty.Error);
        }

        var funding = await FundingWalletAsync(intent, amount.Currency, cancellationToken);

        if (funding.IsFailure)
        {
            return Result.Failure(funding.Error);
        }

        var canArrive = funding.Value.CanCredit(amount);

        if (canArrive && counterparty.Value.CanDebit(amount))
        {
            return Result.Success();
        }

        return Result.Failure((canArrive ? counterparty.Value : funding.Value).Status switch
        {
            WalletStatus.Active => Error.Conflict(
                FinancialErrorCodes.InsufficientFunds,
                "The wallet this payment went into no longer holds enough, so nothing was refunded."),
            WalletStatus.Frozen => Error.Conflict(
                FinancialErrorCodes.WalletFrozen,
                "The wallet this payment went into is frozen, so nothing was refunded."),
            _ => Error.Conflict(
                FinancialErrorCodes.WalletClosed,
                "The wallet behind this payment is closed, so nothing was refunded. "
                + "A member's wallet is closed when their account is deleted.")
        });
    }

    private async Task<Result> PostCaptureAsync(
        PaymentIntent intent, Money amount, CancellationToken cancellationToken)
    {
        var counterparty = await CounterpartyAsync(intent, amount.Currency, cancellationToken);

        if (counterparty.IsFailure)
        {
            return Result.Failure(counterparty.Error);
        }

        var funding = await FundingWalletAsync(intent, amount.Currency, cancellationToken);

        if (funding.IsFailure)
        {
            return Result.Failure(funding.Error);
        }

        var legs = BuildLegs(
            amount, funding.Value, counterparty.Value, EntryTypeFor(intent.Purpose), inbound: true);

        if (legs.IsFailure)
        {
            return Result.Failure(legs.Error);
        }

        var posting = await _ledger.PostAsync(
            new LedgerPostingRequest
            {
                TransactionType = TransactionTypeFor(intent.Purpose),
                Amount = amount,
                Description = intent.Description,
                Audit = AuditStamp.Create(
                    FinancialActor.Member(intent.PayerUserId),
                    FinancialSource.Api,
                    $"Payment captured: {intent.Description}"),
                Legs = legs.Value,
                Subject = intent.Subject,
                InitiatedByUserId = intent.PayerUserId,
                Reference = $"capture:{intent.Id.Value:N}",
                CountryCode = intent.CountryCode
            },
            cancellationToken);

        return posting.IsSuccess ? Result.Success() : Result.Failure(posting.Error);
    }

    /// <summary>
    /// The member a refund takes money back from, if it is a member (7 Nov 2026).
    /// <para>
    /// A refund debits the counterparty the capture credited, so the payee is that wallet's owner
    /// when the wallet is a person's: the depositor, for a deposit. The platform's revenue wallet has
    /// no person behind it, and the answer is null. Resolved here, where the debit is decided, rather
    /// than guessed later from the payer: the two are the same person today only because a deposit is
    /// the one purpose that credits a member.
    /// </para>
    /// </summary>
    private async Task<Guid?> PayeeAsync(
        PaymentIntent intent, string currency, CancellationToken cancellationToken)
    {
        var counterparty = await CounterpartyAsync(intent, currency, cancellationToken);

        return counterparty.IsSuccess && counterparty.Value.OwnerType == FinancialAccountType.Personal
            ? counterparty.Value.OwnerId
            : null;
    }

    private async Task<Result> PostRefundAsync(
        PaymentIntent intent, RefundRecord refund, CancellationToken cancellationToken)
    {
        var amount = AmountOf(intent, refund);

        // The refund reverses whatever the capture did, so it debits the same counterparty. A refund
        // of a deposit takes the money back out of the member's own wallet — and is refused when they
        // have already spent it, which is the correct answer rather than a negative balance.
        var counterparty = await CounterpartyAsync(intent, amount.Currency, cancellationToken);

        if (counterparty.IsFailure)
        {
            return Result.Failure(counterparty.Error);
        }

        var funding = await FundingWalletAsync(intent, amount.Currency, cancellationToken);

        if (funding.IsFailure)
        {
            return Result.Failure(funding.Error);
        }

        // Outbound: the counterparty is debited and the funding side credited. For a wallet payment
        // that puts the money back where it came from, which is the member's own balance.
        var legs = BuildLegs(
            amount, funding.Value, counterparty.Value, LedgerEntryType.Refund, inbound: false);

        if (legs.IsFailure)
        {
            return Result.Failure(legs.Error);
        }

        var posting = await _ledger.PostAsync(
            new LedgerPostingRequest
            {
                TransactionType = TransactionType.Refund,
                Amount = amount,
                Description = $"Refund: {intent.Description}",
                Audit = AuditStamp.Create(
                    FinancialActor.System(nameof(PaymentProcessor)),
                    FinancialSource.Api,
                    $"Refund ({refund.Reason}) against {intent.Description}"),
                Legs = legs.Value,
                Subject = intent.Subject,
                InitiatedByUserId = intent.PayerUserId,
                Reference = $"refund:{refund.RefundId:N}",
                CountryCode = intent.CountryCode
            },
            cancellationToken);

        return posting.IsSuccess ? Result.Success() : Result.Failure(posting.Error);
    }

    /// <summary>
    /// Which wallet the money lands in — and it is never one a request body named.
    /// <para>
    /// A purchase credits the platform's revenue wallet. A deposit credits the primary wallet on the
    /// <em>intent's own account</em>, which was resolved from the payer when the intent was created.
    /// There is no path from a client field to a wallet identifier, which is why deposit is an enum
    /// member rather than a destination.
    /// </para>
    /// </summary>
    private async Task<Result<Wallet>> CounterpartyAsync(
        PaymentIntent intent, string currency, CancellationToken cancellationToken)
    {
        if (intent.Purpose == PaymentPurpose.Deposit)
        {
            var payerWallet = await _identities.PrimaryWalletAsync(
                intent.AccountId, currency, cancellationToken);

            return payerWallet is null
                ? Result.Failure<Wallet>(Error.Unexpected(
                    FinancialErrorCodes.WalletNotFound,
                    "The payer has no primary wallet in this currency to deposit into."))
                : Result.Success(payerWallet);
        }

        var revenue = await _identities.PlatformWalletAsync(
            WalletType.Revenue, currency, cancellationToken);

        return revenue is null
            ? Result.Failure<Wallet>(Error.Unexpected(
                FinancialErrorCodes.WalletNotFound,
                "The platform has no revenue wallet in this currency. "
                + "The reference-data seeder opens them; check that it ran."))
            : Result.Success(revenue);
    }

    private static TransactionType TransactionTypeFor(PaymentPurpose purpose) =>
        purpose == PaymentPurpose.Deposit ? TransactionType.Deposit : TransactionType.Payment;

    private static LedgerEntryType EntryTypeFor(PaymentPurpose purpose) =>
        purpose == PaymentPurpose.Deposit ? LedgerEntryType.Deposit : LedgerEntryType.Payment;

    /// <summary>
    /// The two legs every external movement has.
    /// <para>
    /// Inbound: clearing debited, the counterparty credited. Outbound: the reverse. Both balance,
    /// which is the invariant the posting service refuses to violate — and the clearing wallet is the
    /// only account on the platform allowed to run negative, which is what lets money arriving from
    /// outside have an inside counterparty at all.
    /// </para>
    /// </summary>
    /// <summary>
    /// Where the money comes from, which is not always outside the platform.
    /// <para>
    /// <b>Clearing is the account money crosses when it enters or leaves.</b> It is the only wallet
    /// allowed to run negative, precisely because it stands in for the outside world while a
    /// provider settles.
    /// </para>
    /// <para>
    /// <b>A wallet payment never crosses it.</b> The money is already inside: it moves from the
    /// member's own balance to whoever is being paid, and routing it through clearing would post a
    /// debit against the outside world for money that never came from there — leaving clearing
    /// permanently short by every wallet payment ever made, and the member's balance untouched.
    /// </para>
    /// </summary>
    private async Task<Result<Wallet>> FundingWalletAsync(
        PaymentIntent intent, string currency, CancellationToken cancellationToken)
    {
        if (intent.MethodKind != PaymentMethodKind.Wallet)
        {
            var clearing = await _identities.PlatformWalletAsync(
                WalletType.Clearing, currency, cancellationToken);

            return clearing is null
                ? Result.Failure<Wallet>(Error.Unexpected(
                    FinancialErrorCodes.WalletNotFound,
                    "The platform has no clearing wallet in this currency. "
                    + "The reference-data seeder opens them; check that it ran."))
                : Result.Success(clearing);
        }

        var payer = await _identities.PrimaryWalletAsync(intent.AccountId, currency, cancellationToken);

        return payer is null
            ? Result.Failure<Wallet>(Error.Conflict(
                FinancialErrorCodes.WalletNotFound,
                $"You do not have a {currency} balance to pay from."))
            : Result.Success(payer);
    }

    private static Result<IReadOnlyList<LedgerPostingLeg>> BuildLegs(
        Money amount,
        Wallet funding,
        Wallet counterparty,
        LedgerEntryType entryType,
        bool inbound)
    {
        var clearing = funding;

        IReadOnlyList<LedgerPostingLeg> legs = inbound
            ?
            [
                new LedgerPostingLeg
                {
                    WalletId = clearing.Id,
                    Direction = LedgerDirection.Debit,
                    Amount = amount,
                    EntryType = entryType
                },
                new LedgerPostingLeg
                {
                    WalletId = counterparty.Id,
                    Direction = LedgerDirection.Credit,
                    Amount = amount,
                    EntryType = entryType
                }
            ]
            :
            [
                new LedgerPostingLeg
                {
                    WalletId = counterparty.Id,
                    Direction = LedgerDirection.Debit,
                    Amount = amount,
                    EntryType = entryType
                },
                new LedgerPostingLeg
                {
                    WalletId = clearing.Id,
                    Direction = LedgerDirection.Credit,
                    Amount = amount,
                    EntryType = entryType
                }
            ];

        return Result.Success(legs);
    }

    /// <summary>
    /// Asks the provider to let the member's money go, and says what it answered.
    /// <para>
    /// Never throws. This runs on a path that is already failing, and a provider that cannot be
    /// reached to void a hold must not also lose the record of the capture that was refused.
    /// </para>
    /// </summary>
    private async Task<GatewayOutcome> ReleaseHoldAsync(
        IPaymentGateway gateway, PaymentIntent intent, CancellationToken cancellationToken)
    {
        try
        {
            var voided = await gateway.CancelAsync(Request(intent, null), cancellationToken);

            return voided.Outcome;
        }
#pragma warning disable CA1031 // The capture failure is the news; this is the attempt to soften it.
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Voiding the authorisation for payment {PaymentIntentId} at {Provider} threw.",
                intent.Id.Value,
                gateway.Provider);

            return GatewayOutcome.Unavailable;
        }
#pragma warning restore CA1031
    }

    private static PaymentGatewayRequest Request(PaymentIntent intent, string? clientContext) =>
        new()
        {
            PaymentIntentId = intent.Id.Value,
            Amount = intent.Amount,
            MethodKind = intent.MethodKind,
            Description = intent.Description,
            ClientContext = clientContext,
            ExternalReference = intent.GatewayExternalReference,
            CountryCode = intent.CountryCode,
            PayerUserId = intent.PayerUserId,
            AccountId = intent.AccountId.Value,
            IdempotencyKey = intent.IdempotencyKey
        };
}
