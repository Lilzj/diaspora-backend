using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Mapping;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.Payments;

/// <summary>
/// Refunds a captured payment. The same sum as a refund that waits for its provider's answer asks for that one again.
/// </summary>
public sealed class IssueRefundCommandHandler
    : ICommandHandler<IssueRefundCommand, PaymentIntentResponse>
{
    private readonly IPaymentIntentRepository _intents;
    private readonly RefundIssuer _refunds;
    private readonly PaymentParties _parties;
    private readonly FinancialAuthorizationService _authorization;
    private readonly CurrencyCatalog _currencies;
    private readonly IUnitOfWork _unitOfWork;

    public IssueRefundCommandHandler(
        IPaymentIntentRepository intents,
        RefundIssuer refunds,
        PaymentParties parties,
        FinancialAuthorizationService authorization,
        CurrencyCatalog currencies,
        IUnitOfWork unitOfWork)
    {
        _intents = intents;
        _refunds = refunds;
        _parties = parties;
        _authorization = authorization;
        _currencies = currencies;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<PaymentIntentResponse>> Handle(
        IssueRefundCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var intent = await _intents.FindAsync(
            PaymentIntentId.From(command.PaymentIntentId), cancellationToken);

        if (intent is null)
        {
            return Result.Failure<PaymentIntentResponse>(Error.NotFound(
                FinancialErrorCodes.PaymentIntentNotFound, "That payment does not exist."));
        }

        if (_authorization.UserIdOrNull() is { } staff
            && await _parties.IsBetweenAsync(intent, staff, cancellationToken))
        {
            return Result.Failure<PaymentIntentResponse>(Error.Forbidden(
                FinancialErrorCodes.RefundOfOwnPayment,
                "You made this payment or were paid by it, so another member of staff has to decide about it."));
        }

        // What somebody was paid they give back themselves, and only they can say that they did.
        if (!Enum.TryParse<RefundReason>(command.Reason, true, out var reason) || reason == RefundReason.GivenBack)
        {
            return Result.Failure<PaymentIntentResponse>(Error.Validation(
                FinancialErrorCodes.RefundNotAllowed,
                $"'{command.Reason}' is not a refund reason the platform records."));
        }

        var facts = await _currencies.FactsAsync(intent.Currency, cancellationToken);

        var underWay = intent.RefundUnderWay;

        var amount = command.Amount is { } value
            ? Money.FromAmount(value, facts.Code, facts.Exponent)
            : underWay is null
                ? intent.RefundableRemaining
                : Money.FromMinorUnits(underWay.AmountMinorUnits, facts.Code, facts.Exponent);

        if (amount.IsZero)
        {
            return Result.Failure<PaymentIntentResponse>(Error.Conflict(
                FinancialErrorCodes.RefundExceedsCaptured,
                "There is nothing left to refund on this payment."));
        }

        Result<RefundRecord> refunded;

        try
        {
            refunded = underWay is not null && underWay.AmountMinorUnits == amount.MinorUnits
                ? await _refunds.AskAgainAsync(intent, underWay, cancellationToken)
                : await _refunds.IssueAsync(
                    intent,
                    amount,
                    reason,
                    _authorization.UserIdOrNull(),
                    command.Note,
                    cancellationToken: cancellationToken);
        }
        catch (DomainException exception)
        {
            return Result.Failure<PaymentIntentResponse>(
                Error.Conflict(exception.Code, exception.Message));
        }

        if (refunded.IsFailure)
        {
            return Result.Failure<PaymentIntentResponse>(refunded.Error);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(FinancialMapper.ToResponse(intent, facts.Symbol));
    }
}
