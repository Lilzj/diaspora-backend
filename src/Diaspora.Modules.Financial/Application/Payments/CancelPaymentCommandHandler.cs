using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Mapping;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.Payments;

/// <summary>Cancels a payment that has not been captured.</summary>
public sealed class CancelPaymentCommandHandler
    : ICommandHandler<CancelPaymentCommand, PaymentIntentResponse>
{
    private readonly IPaymentIntentRepository _intents;
    private readonly PaymentProcessor _processor;
    private readonly FinancialAuthorizationService _authorization;
    private readonly CurrencyCatalog _currencies;
    private readonly IUnitOfWork _unitOfWork;

    public CancelPaymentCommandHandler(
        IPaymentIntentRepository intents,
        PaymentProcessor processor,
        FinancialAuthorizationService authorization,
        CurrencyCatalog currencies,
        IUnitOfWork unitOfWork)
    {
        _intents = intents;
        _processor = processor;
        _authorization = authorization;
        _currencies = currencies;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<PaymentIntentResponse>> Handle(
        CancelPaymentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var caller = _authorization.RequireUserId();

        if (caller.IsFailure)
        {
            return Result.Failure<PaymentIntentResponse>(caller.Error);
        }

        var intent = await _intents.FindAsync(
            PaymentIntentId.From(command.PaymentIntentId), cancellationToken);

        if (intent is null
            || (intent.PayerUserId != caller.Value
                && !_authorization.Has(FinancialPermissions.PaymentsManageAny)))
        {
            return Result.Failure<PaymentIntentResponse>(Error.NotFound(
                FinancialErrorCodes.PaymentIntentNotFound, "That payment does not exist."));
        }

        var stopped = await _processor.StopAsync(intent, cancellationToken);

        // Also when it was not stopped: the provider may have said that it has the money.
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (stopped.IsFailure)
        {
            return Result.Failure<PaymentIntentResponse>(stopped.Error);
        }

        var symbol = await _currencies.SymbolAsync(intent.Currency, cancellationToken);

        return Result.Success(FinancialMapper.ToResponse(intent, symbol));
    }
}
