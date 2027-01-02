using Diaspora.Application.Abstractions;
using Diaspora.Modules.Financial.Application.Mapping;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.Payments;

/// <summary>Reads one payment, for whoever made it, whoever it went to and staff.</summary>
public sealed class GetPaymentIntentQueryHandler
    : IQueryHandler<GetPaymentIntentQuery, PaymentIntentResponse>
{
    private readonly IPaymentIntentRepository _intents;
    private readonly PaymentParties _parties;
    private readonly FinancialAuthorizationService _authorization;
    private readonly CurrencyCatalog _currencies;

    public GetPaymentIntentQueryHandler(
        IPaymentIntentRepository intents,
        PaymentParties parties,
        FinancialAuthorizationService authorization,
        CurrencyCatalog currencies)
    {
        _intents = intents;
        _parties = parties;
        _authorization = authorization;
        _currencies = currencies;
    }

    public async Task<Result<PaymentIntentResponse>> Handle(
        GetPaymentIntentQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var caller = _authorization.RequireUserId();

        if (caller.IsFailure)
        {
            return Result.Failure<PaymentIntentResponse>(caller.Error);
        }

        var intent = await _intents.FindAsync(
            PaymentIntentId.From(query.PaymentIntentId), cancellationToken);

        var wasPaid = intent is not null
            && intent.PayerUserId != caller.Value
            && await _parties.WasPaidAsync(intent, caller.Value, cancellationToken);

        if (intent is null
            || (intent.PayerUserId != caller.Value
                && !wasPaid
                && !_authorization.Has(FinancialPermissions.PaymentsManageAny)))
        {
            return Result.Failure<PaymentIntentResponse>(Error.NotFound(
                FinancialErrorCodes.PaymentIntentNotFound, "That payment does not exist."));
        }

        var symbol = await _currencies.SymbolAsync(intent.Currency, cancellationToken);

        return Result.Success(wasPaid
            ? FinancialMapper.ToPayeeResponse(intent, symbol)
            : FinancialMapper.ToResponse(intent, symbol));
    }
}
