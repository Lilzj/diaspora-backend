using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Webhooks;
using Diaspora.Modules.Financial.Extensibility.Gateways;
using Diaspora.Modules.Financial.Observability;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Webhooks;

/// <summary>
/// Turns a provider's callback into a state change, or refuses it.
/// <para>
/// <b>Four gates, in this order, and none of them is skippable.</b> A registered processor for the
/// named provider; a signature that verifies over the raw body; an event identifier not seen before;
/// and a transition the aggregate itself allows. A callback that fails any of them is <em>recorded</em>
/// and does nothing — because "we received something we could not verify" and "we received nothing"
/// are the two most different answers to why a member was not charged, and a system that stores only
/// what it acted on cannot tell them apart.
/// </para>
/// <para>
/// <b>The provider says what happened; the platform decides what that means.</b> The adapter
/// translates a payload into an outcome and a reference. Whether that outcome is legal for the intent
/// in question is the state machine's decision, made afterwards — which is what stops a compromised
/// or buggy provider driving an intent somewhere the platform forbids. A "captured" callback for an
/// already-captured intent is refused by <c>PaymentIntent.Capture</c>, and the ledger's reference
/// idempotency refuses the posting behind it as well. Two independent barriers, because this is the
/// path where a duplicate costs real money.
/// </para>
/// <para>
/// <b>An unmatched or unrecognised callback is a success, not an error.</b> Answering 4xx to a
/// provider for a payment this deployment does not know about buys an unbounded redelivery loop
/// against a reference that will never resolve. The refusal that <em>is</em> reported as a failure is
/// the signature — because a signature that does not verify should be loud.
/// </para>
/// <para>
/// <b>Two callbacks are sent back to come again:</b> news of a refund while a refund of ours waits for its answer, and
/// news of money that its provider then could not be reached about. Nothing of either is recorded, or it would be a
/// duplicate when it returns.
/// </para>
/// </summary>
public sealed class ProcessPaymentWebhookCommandHandler
    : ICommandHandler<ProcessPaymentWebhookCommand, WebhookAcknowledgementResponse>
{
    private readonly IEnumerable<IPaymentWebhookProcessor> _processors;
    private readonly IProcessedWebhookEventRepository _events;
    private readonly IPaymentIntentRepository _intents;
    private readonly PaymentProcessor _payments;
    private readonly RefundIssuer _refunds;
    private readonly CurrencyCatalog _currencies;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;
    private readonly ILogger<ProcessPaymentWebhookCommandHandler> _logger;

    public ProcessPaymentWebhookCommandHandler(
        IEnumerable<IPaymentWebhookProcessor> processors,
        IProcessedWebhookEventRepository events,
        IPaymentIntentRepository intents,
        PaymentProcessor payments,
        RefundIssuer refunds,
        CurrencyCatalog currencies,
        IUnitOfWork unitOfWork,
        IGuidGenerator guids,
        IClock clock,
        ILogger<ProcessPaymentWebhookCommandHandler> logger)
    {
        _processors = processors;
        _events = events;
        _intents = intents;
        _payments = payments;
        _refunds = refunds;
        _currencies = currencies;
        _unitOfWork = unitOfWork;
        _guids = guids;
        _clock = clock;
        _logger = logger;
    }

    public async Task<Result<WebhookAcknowledgementResponse>> Handle(
        ProcessPaymentWebhookCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var provider = ProcessedWebhookEvent.NormalizeProvider(command.Provider);
        var processor = _processors.FirstOrDefault(candidate =>
            string.Equals(candidate.Provider, provider, StringComparison.OrdinalIgnoreCase));

        if (processor is null)
        {
            // Not recorded. There is nothing to de-duplicate against and no signature to have
            // verified, so a row here would be an unauthenticated caller writing to the database.
            FinancialTelemetry.WebhooksReceived.Add(
                1, new KeyValuePair<string, object?>("outcome", "provider_unknown"));

            return Result.Failure<WebhookAcknowledgementResponse>(Error.NotFound(
                FinancialErrorCodes.WebhookProviderUnknown,
                "No callback processor is registered for that provider."));
        }

        var result = await processor.ProcessAsync(
            new PaymentWebhookEnvelope
            {
                Provider = provider,
                RawBody = command.RawBody,
                Headers = command.Headers,
                ReceivedAt = _clock.UtcNow
            },
            cancellationToken);

        if (!result.IsVerified)
        {
            // Also not recorded, and for the same reason: anybody can post an unsigned body, and a
            // table anybody can write a row to is a table anybody can fill. The counter is the
            // signal, and it is the one worth alerting on.
            FinancialTelemetry.WebhooksReceived.Add(
                1,
                new KeyValuePair<string, object?>("provider", provider),
                new KeyValuePair<string, object?>("outcome", "unverified"));

            _logger.LogWarning(
                "Rejected a {Provider} callback whose signature did not verify.", provider);

            return Result.Failure<WebhookAcknowledgementResponse>(Error.Validation(
                FinancialErrorCodes.WebhookSignatureInvalid,
                "That callback's signature did not verify."));
        }

        var eventId = string.IsNullOrWhiteSpace(result.EventId)
            ? ProcessedWebhookEvent.DeriveEventId(command.RawBody)
            : result.EventId.Trim();

        if (await _events.FindAsync(provider, eventId, cancellationToken) is { } already)
        {
            FinancialTelemetry.WebhooksReceived.Add(
                1,
                new KeyValuePair<string, object?>("provider", provider),
                new KeyValuePair<string, object?>("outcome", "duplicate"));

            return Result.Success(new WebhookAcknowledgementResponse
            {
                Outcome = already.Outcome.ToString(),
                WasDuplicate = true,
                Detail = already.Detail
            });
        }

        var applied = await ApplyAsync(provider, eventId, result, cancellationToken);

        if (applied.IsFailure)
        {
            FinancialTelemetry.WebhooksReceived.Add(
                1,
                new KeyValuePair<string, object?>("provider", provider),
                new KeyValuePair<string, object?>("outcome", "later"));

            return Result.Failure<WebhookAcknowledgementResponse>(applied.Error);
        }

        var record = applied.Value;

        _events.Add(record);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        FinancialTelemetry.WebhooksReceived.Add(
            1,
            new KeyValuePair<string, object?>("provider", provider),
            new KeyValuePair<string, object?>("outcome", record.Outcome.ToString()));

        return Result.Success(new WebhookAcknowledgementResponse
        {
            Outcome = record.Outcome.ToString(),
            WasDuplicate = false,
            Detail = record.Detail
        });
    }

    /// <summary>What to record about a callback, or a failure when it has to come again.</summary>
    private async Task<Result<ProcessedWebhookEvent>> ApplyAsync(
        string provider,
        string eventId,
        PaymentWebhookResult result,
        CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        Result<ProcessedWebhookEvent> Record(
            WebhookOutcome outcome, PaymentIntentId? intentId = null, string? detail = null) =>
            Result.Success(ProcessedWebhookEvent.Record(
                WebhookEventId.From(_guids.NewSequentialGuid()),
                provider,
                eventId,
                outcome,
                now,
                result.EventKind,
                result.ExternalReference,
                intentId,
                detail));

        if (!result.IsRecognized || string.IsNullOrWhiteSpace(result.ExternalReference))
        {
            return Record(WebhookOutcome.Ignored, detail: "Not a payment this platform tracks.");
        }

        var intent = await FindIntentAsync(provider, result.ExternalReference, cancellationToken);

        if (intent is null)
        {
            return Record(WebhookOutcome.Unmatched, detail: "No payment matched that reference.");
        }

        // A callback naming a different currency from the intent it claims to be about is either a
        // provider defect or somebody replaying one intent's signature against another. Either way
        // the platform does not convert, so there is no reading of it that is safe to act on.
        if (result.Currency is { } currency
            && Money.NormalizeCurrency(currency) is { } normalized
            && !string.Equals(normalized, intent.Currency, StringComparison.Ordinal))
        {
            return Record(WebhookOutcome.Refused, intent.Id, "The callback's currency is not the payment's.");
        }

        if (result.PageReference is { } page
            && KindOf(result) == PaymentEventKinds.Cancelled
            && !intent.WaitsOn(page))
        {
            return Record(WebhookOutcome.Ignored, intent.Id, "This payment does not wait for that page.");
        }

        try
        {
            var changed = await TransitionAsync(provider, intent, result, cancellationToken);

            if (changed.IsSuccess)
            {
                return Record(WebhookOutcome.Applied, intent.Id, result.EventKind);
            }

            // Nothing is written down, and it comes again.
            if (changed.Error.Code is FinancialErrorCodes.RefundUnderWay
                or FinancialErrorCodes.PaymentGatewayUnavailable)
            {
                return Result.Failure<ProcessedWebhookEvent>(changed.Error);
            }

            // A capture this platform could not complete is not a callback it refused. Recording
            // both as `Refused` put a payment holding somebody's money in the same bucket as a
            // replayed event, and nothing downstream could tell them apart.
            var outcome = changed.Error.Code == FinancialErrorCodes.PaymentCaptureFailed
                ? WebhookOutcome.CaptureFailed
                : WebhookOutcome.Refused;

            return Record(outcome, intent.Id, changed.Error.Code);
        }
        catch (DomainException exception)
        {
            // The state machine said no. That is the aggregate doing its job — a redelivered capture
            // for an intent that is already captured lands here — and it is recorded rather than
            // thrown, so the provider gets a 200 and stops redelivering.
            _logger.LogInformation(
                "A {Provider} '{EventKind}' callback was refused by the payment state machine: {Code}.",
                provider,
                result.EventKind,
                exception.Code);

            return Record(WebhookOutcome.Refused, intent.Id, exception.Code);
        }
    }

    /// <summary>
    /// Finds the intent a callback is about.
    /// <para>
    /// By the provider's own reference first, which is the join key. A provider that echoes the
    /// platform's identifier back — several do, and the shipped simulator does when it has nothing of
    /// its own — is handled second, so a callback that arrives before the authorisation response has
    /// been persisted still lands on the right intent instead of on none.
    /// </para>
    /// </summary>
    private async Task<PaymentIntent?> FindIntentAsync(
        string provider, string externalReference, CancellationToken cancellationToken)
    {
        var byReference = await _intents.FindByExternalReferenceAsync(
            provider, externalReference, cancellationToken);

        if (byReference is not null)
        {
            return byReference;
        }

        return Guid.TryParse(externalReference, out var parsed)
            ? await _intents.FindAsync(PaymentIntentId.From(parsed), cancellationToken)
            : null;
    }

    private async Task<Result> TransitionAsync(
        string provider,
        PaymentIntent intent,
        PaymentWebhookResult result,
        CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        // The provider that signed the callback, not one from its body. An intent that has never
        // seen an adapter takes the name from the verified route segment.
        //
        // **The reference stored here is the provider's, not the one that found this intent.**
        // A Checkout session correlates on `client_reference_id`, which is this platform's own id;
        // storing that as the gateway reference overwrote the `cs_…` the adapter had recorded at
        // authorisation, and the next call to Stripe quoted a guid it had never heard of. Preferring
        // what is already on the intent keeps a good reference when an event carries none, and the
        // correlation handle stays the last resort it always was.
        var gateway = GatewayReference.Create(
            intent.GatewayProvider ?? provider,
            result.ProviderReference ?? intent.GatewayExternalReference ?? result.ExternalReference!,
            result.ExternalStatus);

        switch (KindOf(result))
        {
            // Nothing waits for that money: the payment has ended, or has its money already.
            case PaymentEventKinds.Authorized
                when intent.Status is not (PaymentIntentStatus.Draft or PaymentIntentStatus.Pending):
            {
                var turnedDown = await _payments.TurnDownAsync(
                    intent, gateway, await AmountAsync(intent, result, cancellationToken), cancellationToken);

                return turnedDown.IsFailure && turnedDown.Error.Code == FinancialErrorCodes.PaymentCaptureFailed
                    ? NeedsSomebody(provider, intent, turnedDown.Error)
                    : turnedDown;
            }

            case PaymentEventKinds.Authorized:
            {
                intent.Authorize(_guids.NewSequentialGuid(), gateway, now);
                _intents.Update(intent);

                // **And then take it.** Checkout sessions are opened with
                // `capture_method=manual`, so completing one authorises the money and holds it;
                // the provider will not move it until this platform asks. Nothing asked. Every
                // payment ever made through a hosted page sat `Authorized` for ever — the donation
                // stayed `Pending`, no ledger entry was written, the campaign showed nothing
                // raised, and the member's money sat held at the provider having left their
                // account's available balance in every way that matters to them.
                //
                // `CaptureAsync`, not `ConfirmCaptureAsync`. The latter records a capture the
                // provider has *already* performed and is what the `captured` case below is for;
                // calling it here would write a capture that never happened, leaving the ledger
                // claiming money the provider is still holding. That is the one outcome worse than
                // not capturing at all.
                //
                // Nothing on this platform defers a capture on purpose: there is no escrow, and
                // `NoEscrowDisclosure` tells members so. An authorisation with no capture behind it
                // is not a policy here, it is an unfinished payment.
                var authorised = await AmountAsync(intent, result, cancellationToken);
                var taken = await _payments.CaptureAsync(intent, authorised, cancellationToken);

                // Called off counts as done too: what it was for had ended, and nothing was taken.
                if (taken.IsSuccess || intent.Status == PaymentIntentStatus.Cancelled)
                {
                    return Result.Success();
                }

                // It may have been taken, or not. The authorisation is not kept either, so that all of it is done again.
                if (taken.Error.Code == FinancialErrorCodes.PaymentGatewayUnavailable)
                {
                    return taken;
                }

                // **The authorisation stays.** It happened: the provider is holding the member's
                // money whether or not this platform managed to take it, and `Fail` is terminal —
                // telling a member their payment failed while their money is reserved is the one
                // reading worse than saying nothing.
                //
                // What must not stay is the silence. This returned the capture's error like any
                // other refusal, so it was filed as `Refused` beside replays and wrong currencies
                // — outcomes where nothing was owed and nothing was taken. Here the payment stops
                // at `Authorized` until the provider tells that the money has gone back: expiry covers
                // `Draft` and `Pending` only, reconciliation is deliberately passive, and no sweep
                // retries a capture.
                return NeedsSomebody(provider, intent, taken.Error);
            }

            case PaymentEventKinds.Captured:
            {
                var amount = await AmountAsync(intent, result, cancellationToken);
                var captured = await _payments.ConfirmCaptureAsync(
                    intent, amount, gateway, cancellationToken);

                return captured.IsSuccess ? captured : NeedsSomebody(provider, intent, captured.Error);
            }

            case PaymentEventKinds.Failed:
                intent.Fail(
                    _guids.NewSequentialGuid(),
                    result.FailureCode,
                    result.FailureMessage,
                    isRetryable: false,
                    now,
                    intent.GatewayProvider);
                _intents.Update(intent);

                return Result.Success();

            case PaymentEventKinds.Cancelled:
                intent.Cancel(now);
                _intents.Update(intent);

                return Result.Success();

            case PaymentEventKinds.Settled:
                intent.Settle(now, result.ExternalStatus);
                _intents.Update(intent);

                return Result.Success();

            case PaymentEventKinds.Refunded:
                return await _refunds.HearAsync(
                    intent,
                    await AmountAsync(intent, result, cancellationToken),
                    result.AmountIsTotalSoFar,
                    result.ExternalReference,
                    cancellationToken);

            default:
                return Result.Failure(Error.Validation(
                    FinancialErrorCodes.WebhookUnrecognized,
                    "That event kind is not one this platform acts on."));
        }
    }

    private static string? KindOf(PaymentWebhookResult result) => result.EventKind?.Trim().ToLowerInvariant();

    /// <summary>
    /// The provider has money for a payment, and the platform could not take it or could not write it down.
    /// </summary>
    private Result NeedsSomebody(string provider, PaymentIntent intent, Error error)
    {
        FinancialTelemetry.CapturesRefused.Add(1, new KeyValuePair<string, object?>("provider", provider));

        _logger.LogError(
            "{Provider} has money for payment {PaymentIntentId} that is not in the books: {Code} {Description}. "
            + "Somebody has to look at it.",
            provider,
            intent.Id.Value,
            error.Code,
            error.Description);

        // Re-coded rather than passed through, so the outcome is decided by what happened and not by whichever code a
        // particular adapter happened to return.
        return Result.Failure(Error.Unexpected(FinancialErrorCodes.PaymentCaptureFailed, error.Description));
    }

    /// <summary>
    /// The amount a callback is about, in minor units, defaulting to the whole intent.
    /// <para>
    /// The provider's figure is taken as-is and then handed to the aggregate, which refuses anything
    /// larger than what was authorised or, for a refund, larger than what remains. The check belongs
    /// there rather than here for the reason the class summary gives: one place decides what is
    /// legal.
    /// </para>
    /// </summary>
    private async Task<Money> AmountAsync(
        PaymentIntent intent, PaymentWebhookResult result, CancellationToken cancellationToken)
    {
        var facts = await _currencies.FactsAsync(intent.Currency, cancellationToken);

        return result.AmountMinorUnits is { } minorUnits and >= 0
            ? Money.FromMinorUnits(minorUnits, facts.Code, facts.Exponent)
            : intent.Amount;
    }
}
