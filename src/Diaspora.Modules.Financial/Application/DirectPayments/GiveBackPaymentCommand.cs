using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Mapping;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using FluentValidation;

namespace Diaspora.Modules.Financial.Application.DirectPayments;

/// <summary>
/// Gives back what another member paid the caller, in whole or in part, at any time (owner, 1 Jan 2027).
/// <para>
/// Not transactional, like every command that gives money back. See <see cref="RefundIssuer"/>.
/// </para>
/// </summary>
[RequirePermission(FinancialPermissions.PaymentsManage)]
[Auditable(Action = "financial.direct_payment.give_back")]
public sealed record GiveBackPaymentCommand : ICommand<PaymentIntentResponse>
{
    public required Guid PaymentIntentId { get; init; }

    public decimal? Amount { get; init; }

    public string? Note { get; init; }

    public required Guid IdempotencyKey { get; init; }
}

public sealed class GiveBackPaymentCommandValidator : AbstractValidator<GiveBackPaymentCommand>
{
    public GiveBackPaymentCommandValidator()
    {
        RuleFor(command => command.Amount).GreaterThan(0m).When(command => command.Amount is not null);
        RuleFor(command => command.Note).MaximumLength(Domain.Policies.FinancialLimits.MaxReasonLength);

        RuleFor(command => command.IdempotencyKey)
            .NotEmpty()
            .WithMessage("This needs a key, so that sending it twice gives back once.");
    }
}

public sealed class GiveBackPaymentCommandHandler : ICommandHandler<GiveBackPaymentCommand, PaymentIntentResponse>
{
    private readonly IPaymentIntentRepository _intents;
    private readonly IRefundRequestRepository _requests;
    private readonly RefundIssuer _refunds;
    private readonly PaymentParties _parties;
    private readonly FinancialAuthorizationService _authorization;
    private readonly CurrencyCatalog _currencies;
    private readonly IClock _clock;
    private readonly IUnitOfWork _unitOfWork;

    public GiveBackPaymentCommandHandler(
        IPaymentIntentRepository intents,
        IRefundRequestRepository requests,
        RefundIssuer refunds,
        PaymentParties parties,
        FinancialAuthorizationService authorization,
        CurrencyCatalog currencies,
        IClock clock,
        IUnitOfWork unitOfWork)
    {
        _intents = intents;
        _requests = requests;
        _refunds = refunds;
        _parties = parties;
        _authorization = authorization;
        _currencies = currencies;
        _clock = clock;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<PaymentIntentResponse>> Handle(
        GiveBackPaymentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var caller = _authorization.RequireUserId();

        if (caller.IsFailure)
        {
            return Result.Failure<PaymentIntentResponse>(caller.Error);
        }

        var intent = await _intents.FindAsync(PaymentIntentId.From(command.PaymentIntentId), cancellationToken);

        if (intent is null || !await _parties.WasPaidAsync(intent, caller.Value, cancellationToken))
        {
            return Result.Failure<PaymentIntentResponse>(Error.NotFound(
                FinancialErrorCodes.PaymentIntentNotFound, "That payment does not exist."));
        }

        if (await _parties.WouldPayThemselvesAsync(intent, caller.Value, cancellationToken))
        {
            return Result.Failure<PaymentIntentResponse>(Error.Forbidden(
                FinancialErrorCodes.RefundOfOwnPayment,
                "You made this payment, so somebody else who runs the organisation has to give it back."));
        }

        if (!intent.Refunds.Any(refund =>
            refund.RefundId == command.IdempotencyKey && refund.Status == RefundStatus.Succeeded))
        {
            try
            {
                var given = await GiveBackAsync(intent, command, caller.Value, cancellationToken);

                if (given.IsFailure)
                {
                    return Result.Failure<PaymentIntentResponse>(given.Error);
                }

                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }

            // Sent twice at once, and the other one was quicker. Sent again, this one finds it made.
            catch (DuplicateRecordException exception)
            {
                throw new ConcurrencyConflictException("This is being given back already. Try again.", exception);
            }
        }

        return Result.Success(FinancialMapper.ToPayeeResponse(
            intent, await _currencies.SymbolAsync(intent.Currency, cancellationToken)));
    }

    private async Task<Result> GiveBackAsync(
        PaymentIntent intent, GiveBackPaymentCommand command, Guid payee, CancellationToken cancellationToken)
    {
        // Written down before, and then something broke. That one is finished, whatever is asked for now.
        if (intent.RefundUnderWay is { } unfinished)
        {
            var again = await _refunds.AskAgainAsync(intent, unfinished, cancellationToken);

            return again.IsFailure ? Result.Failure(again.Error) : Result.Success();
        }

        var left = intent.RefundableRemaining;

        var amount = command.Amount is { } wanted
            ? Money.FromAmount(wanted, intent.Currency, intent.Exponent)
            : left;

        if (left.IsZero || amount.IsZero || amount > left)
        {
            return Result.Failure(Error.Conflict(
                FinancialErrorCodes.RefundExceedsCaptured,
                left.IsZero
                    ? "All of this payment has been given back."
                    : $"There is {left} left of this payment to give back."));
        }

        var request = await _requests.FindOpenAsync(intent.Id, cancellationToken);
        var answers = request is not null && (amount >= request.Amount || amount == left);

        try
        {
            var refund = await _refunds.IssueAsync(
                intent,
                amount,
                RefundReason.GivenBack,
                payee,
                command.Note,
                answers ? request : null,
                command.IdempotencyKey,
                cancellationToken);

            if (refund.IsFailure)
            {
                return Result.Failure(refund.Error.Code == FinancialErrorCodes.InsufficientFunds
                    ? Error.Conflict(
                        refund.Error.Code,
                        intent.PayeeOrganizationId is null
                            ? "There is not enough left in your wallet to give this back. Add money to it first."
                            : "There is not enough left in the organisation's wallet to give this back.")
                    : refund.Error);
            }

            // They asked for it, and they have it. Nobody has to decide anything any more.
            if (answers)
            {
                request!.Approve(payee, command.Note, _clock.UtcNow);
                _requests.Update(request);
            }
        }
        catch (DomainException exception)
        {
            return Result.Failure(Error.Conflict(exception.Code, exception.Message));
        }

        return Result.Success();
    }
}
