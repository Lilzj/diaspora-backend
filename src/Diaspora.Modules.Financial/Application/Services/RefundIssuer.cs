using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Extensibility.Gateways;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Services;

/// <summary>
/// Gives money back through the provider that took it, once per refund (1 Jan 2027).
/// <para>
/// <b>A refund is written down, and saved, before its provider is asked.</b> An answer can get lost on its way here,
/// and by then the money may have left. Whoever tries again finds the refund and asks for that same one. That is why
/// the commands that come here have no transaction around them: it would take back what was written down.
/// </para>
/// <para>
/// <b>No answer is neither a yes nor a no.</b> The refund stays <c>Pending</c>, which keeps its sum out of what is
/// left of the payment. A refusal is an answer: the refund has failed, and the next one is another refund.
/// </para>
/// <para>
/// <b>A provider also tells of refunds by itself</b>, the ones made here among them, and in no promised order. See
/// <see cref="HearAsync"/>.
/// </para>
/// </summary>
public sealed class RefundIssuer
{
    /// <summary>
    /// How long asking again uses the same key. A provider repeats its first answer to a key, a failure of its own
    /// included, so after a while a new key is needed to get another one.
    /// </summary>
    private static readonly TimeSpan OneKey = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How long an answer can still be on its way to whoever asked. Longer than <see cref="OneKey"/>, because the
    /// last to ask under a key may have asked at the end of it.
    /// </summary>
    private static readonly TimeSpan AnswerIsAwaited = TimeSpan.FromMinutes(15);

    private readonly PaymentProcessor _payments;
    private readonly IPaymentIntentRepository _intents;
    private readonly IRefundRequestRepository _requests;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly ILogger<RefundIssuer> _logger;

    public RefundIssuer(
        PaymentProcessor payments,
        IPaymentIntentRepository intents,
        IRefundRequestRepository requests,
        IUnitOfWork unitOfWork,
        IClock clock,
        ILogger<RefundIssuer> logger)
    {
        _payments = payments;
        _intents = intents;
        _requests = requests;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Makes a new refund. Once it is made the caller saves, together with whatever else it decided.
    /// </summary>
    /// <param name="request">The member's request that this refund answers, if there is one.</param>
    /// <param name="refundId">What the refund is called, for somebody who may ask for it twice.</param>
    public async Task<Result<RefundRecord>> IssueAsync(
        PaymentIntent intent,
        Money amount,
        RefundReason reason,
        Guid? issuedByUserId,
        string? note,
        RefundRequest? request = null,
        Guid? refundId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);

        var begun = await _payments.BeginRefundAsync(
            intent, amount, reason, issuedByUserId, note, refundId, cancellationToken);

        if (begun.IsFailure)
        {
            return begun;
        }

        if (request is not null)
        {
            request.AttachRefund(begun.Value.RefundId, _clock.UtcNow);
            _requests.Update(request);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return await AskAsync(intent, begun.Value, mayHaveHappened: false, cancellationToken);
    }

    /// <summary>Asks again for a refund that was never answered. Once it is made the caller saves.</summary>
    public async Task<Result<RefundRecord>> AskAgainAsync(
        PaymentIntent intent, RefundRecord refund, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(refund);

        var possible = await _payments.CanAskForRefundAsync(
            intent,
            Money.FromMinorUnits(refund.AmountMinorUnits, intent.Currency, intent.Exponent),
            cancellationToken);

        if (possible.IsFailure)
        {
            return Result.Failure<RefundRecord>(possible.Error);
        }

        if (_clock.UtcNow - refund.IssuedAt >= OneKey)
        {
            intent.AskAgainForRefund(refund.RefundId, _clock.UtcNow);
            _intents.Update(intent);

            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await AskAsync(intent, refund, mayHaveHappened: true, cancellationToken);
    }

    /// <summary>
    /// Books what a provider says it has given back, as far as it is not in the books.
    /// <para>
    /// <b>A provider tells how much of a payment has gone back so far.</b> What is new is that figure less the books,
    /// so a refund told twice, or after a later one, or by us and by it, is booked once.
    /// </para>
    /// <para>
    /// While an answer to our own asking may still come, nobody can say whether the news is that refund or another
    /// one. The provider is asked to tell it again later, which it does. After that the news is the answer.
    /// </para>
    /// </summary>
    /// <param name="told">The sum that the provider names.</param>
    /// <param name="isTotalSoFar">False for a provider that names each refund by itself.</param>
    public async Task<Result> HearAsync(
        PaymentIntent intent,
        Money told,
        bool isTotalSoFar,
        string? externalReference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(told);

        var news = isTotalSoFar ? told.MinorUnits - intent.RefundedMinorUnits : told.MinorUnits;

        if (news <= 0)
        {
            return Result.Success();
        }

        if (intent.RefundUnderWay is { } ours)
        {
            if (_clock.UtcNow - ours.IssuedAt < AnswerIsAwaited)
            {
                return Result.Failure(Error.ServiceUnavailable(
                    FinancialErrorCodes.RefundUnderWay,
                    "A refund of this payment is being made at this moment. Send this again later."));
            }

            if (news >= ours.AmountMinorUnits)
            {
                var completed = await _payments.CompleteRefundAsync(
                    intent, ours, cancellationToken: cancellationToken);

                if (completed.IsFailure)
                {
                    return Result.Failure(completed.Error);
                }

                news -= ours.AmountMinorUnits;
            }
        }

        if (news == 0)
        {
            return Result.Success();
        }

        var confirmed = await _payments.ConfirmRefundAsync(
            intent,
            Money.FromMinorUnits(news, told.Currency, told.Exponent),
            RefundReason.RequestedByPayer,
            externalReference,
            cancellationToken);

        return confirmed.IsSuccess ? Result.Success() : Result.Failure(confirmed.Error);
    }

    private async Task<Result<RefundRecord>> AskAsync(
        PaymentIntent intent, RefundRecord refund, bool mayHaveHappened, CancellationToken cancellationToken)
    {
        var answer = await _payments.AskForRefundAsync(intent, refund, mayHaveHappened, cancellationToken);

        if (answer.Succeeded)
        {
            var completed = await _payments.CompleteRefundAsync(
                intent, refund, answer.ExternalReference, cancellationToken);

            if (completed.IsFailure)
            {
                // Its wallet was frozen or emptied while the provider was busy. The caller saves nothing, so the
                // refund is still written down as waiting, and asking again finds that it was made.
                _logger.LogError(
                    "{Provider} made refund {RefundId} of payment {PaymentIntentId}, and it could not be booked: "
                    + "{Code} {Description}",
                    intent.GatewayProvider,
                    refund.RefundId,
                    intent.Id.Value,
                    completed.Error.Code,
                    completed.Error.Description);
            }

            return completed;
        }

        if (answer.Outcome != GatewayOutcome.Declined)
        {
            _logger.LogWarning(
                "Refund {RefundId} of payment {PaymentIntentId} was not answered by {Provider}: {Outcome} {Code}. "
                + "It is written down, and trying again asks for the same one.",
                refund.RefundId,
                intent.Id.Value,
                intent.GatewayProvider,
                answer.Outcome,
                answer.FailureCode);

            return Result.Failure<RefundRecord>(Error.ServiceUnavailable(
                FinancialErrorCodes.RefundUnanswered,
                "The provider has not answered, so it is not known yet whether the money is on its way. "
                + "Try again in a moment. It cannot be sent twice."));
        }

        intent.FailRefund(refund.RefundId, _clock.UtcNow);
        _intents.Update(intent);

        // Whoever asked for it can be answered in any way again.
        if (await _requests.FindOpenAsync(intent.Id, cancellationToken) is { } request
            && request.RefundId == refund.RefundId)
        {
            request.DetachRefund(_clock.UtcNow);
            _requests.Update(request);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Failure<RefundRecord>(Error.Conflict(
            FinancialErrorCodes.RefundNotAllowed,
            answer.FailureMessage ?? "The provider refused the refund."));
    }
}
