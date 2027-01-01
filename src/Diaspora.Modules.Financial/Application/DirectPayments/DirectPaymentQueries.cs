using Diaspora.Application.Abstractions;
using Diaspora.Modules.Financial.Application.Mapping;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.DirectPayments;

/// <summary>One payment between two members, for either of them.</summary>
[RequirePermission(FinancialPermissions.PaymentsRead)]
public sealed record GetDirectPaymentQuery : IQuery<DirectPaymentResponse>
{
    public required Guid PaymentIntentId { get; init; }
}

/// <summary>What other members paid the caller. Cursor-paged.</summary>
[RequirePermission(FinancialPermissions.PaymentsRead)]
public sealed record GetReceivedPaymentsQuery : IQuery<IReadOnlyList<DirectPaymentResponse>>
{
    public DateTimeOffset? Before { get; init; }

    public IReadOnlyList<Guid> ExcludeIds { get; init; } = [];

    public int Take { get; init; } = Domain.Policies.FinancialLimits.DefaultLedgerPageSize;
}

public sealed class DirectPaymentQueryHandlers
    : IQueryHandler<GetDirectPaymentQuery, DirectPaymentResponse>,
        IQueryHandler<GetReceivedPaymentsQuery, IReadOnlyList<DirectPaymentResponse>>
{
    private readonly IPaymentIntentRepository _intents;
    private readonly IRefundRequestRepository _requests;
    private readonly FinancialAuthorizationService _authorization;
    private readonly CurrencyCatalog _currencies;
    private readonly PaymentParties _parties;

    public DirectPaymentQueryHandlers(
        IPaymentIntentRepository intents,
        IRefundRequestRepository requests,
        FinancialAuthorizationService authorization,
        CurrencyCatalog currencies,
        PaymentParties parties)
    {
        _intents = intents;
        _requests = requests;
        _authorization = authorization;
        _currencies = currencies;
        _parties = parties;
    }

    public async Task<Result<DirectPaymentResponse>> Handle(
        GetDirectPaymentQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var caller = _authorization.RequireUserId();

        if (caller.IsFailure)
        {
            return Result.Failure<DirectPaymentResponse>(caller.Error);
        }

        var intent = await _intents.FindAsync(PaymentIntentId.From(query.PaymentIntentId), cancellationToken);

        if (intent is not { Purpose: PaymentPurpose.DirectPayment }
            || !await _parties.IsBetweenAsync(intent, caller.Value, cancellationToken))
        {
            return Result.Failure<DirectPaymentResponse>(Error.NotFound(
                FinancialErrorCodes.PaymentIntentNotFound, "That payment does not exist."));
        }

        return Result.Success((await DescribeAsync([intent], caller.Value, cancellationToken))[0]);
    }

    public async Task<Result<IReadOnlyList<DirectPaymentResponse>>> Handle(
        GetReceivedPaymentsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var caller = _authorization.RequireUserId();

        if (caller.IsFailure)
        {
            return Result.Failure<IReadOnlyList<DirectPaymentResponse>>(caller.Error);
        }

        var intents = await _intents.ListReceivedAsync(
            caller.Value, query.Before, query.ExcludeIds, query.Take, cancellationToken);

        return Result.Success(await DescribeAsync(intents, caller.Value, cancellationToken));
    }

    private async Task<IReadOnlyList<DirectPaymentResponse>> DescribeAsync(
        IReadOnlyList<PaymentIntent> intents, Guid reader, CancellationToken cancellationToken)
    {
        var requests = await _requests.FindLatestAsync([.. intents.Select(intent => intent.Id)], cancellationToken);
        var currencies = await _currencies.AllAsync(cancellationToken);

        var others = await _parties.FindOthersAsync(intents, reader, cancellationToken);

        return
        [
            .. intents.Select(intent =>
            {
                var symbol = currencies.TryGetValue(intent.Currency, out var facts) ? facts.Symbol : null;

                var request = requests.TryGetValue(intent.Id.Value, out var latest)
                    ? FinancialMapperExtensions.ToResponse(latest, symbol)
                    : null;

                return new DirectPaymentResponse
                {
                    Payment = intent.PayerUserId == reader
                        ? FinancialMapper.ToResponse(intent, symbol)
                        : FinancialMapper.ToPayeeResponse(intent, symbol),
                    OtherParty = others.GetValueOrDefault(intent.Id.Value),
                    RefundRequest = intent.PayerUserId == reader || request is null
                        ? request
                        : request with { DecisionNote = null }
                };
            })
        ];
    }
}
