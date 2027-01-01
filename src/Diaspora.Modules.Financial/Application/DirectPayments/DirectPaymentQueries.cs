using Diaspora.Application.Abstractions;
using Diaspora.Modules.Financial.Application.Mapping;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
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
    private readonly IMemberProfileService _members;

    public DirectPaymentQueryHandlers(
        IPaymentIntentRepository intents,
        IRefundRequestRepository requests,
        FinancialAuthorizationService authorization,
        CurrencyCatalog currencies,
        IMemberProfileService members)
    {
        _intents = intents;
        _requests = requests;
        _authorization = authorization;
        _currencies = currencies;
        _members = members;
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
            || (intent.PayerUserId != caller.Value && !intent.WentTo(caller.Value)))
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

        var members = await _members.ResolveAsync(
            [.. intents.Select(intent => OtherOf(intent, reader)).OfType<Guid>().Distinct().Select(UserId.From)],
            cancellationToken);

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
                    OtherParty = OtherOf(intent, reader) is { } other && members.TryGetValue(other, out var member)
                        ? new PaymentPartyResponse
                        {
                            UserId = other, Name = member.DisplayName, IsErased = member.IsErased
                        }
                        : null,
                    RefundRequest = intent.PayerUserId == reader || request is null
                        ? request
                        : request with { DecisionNote = null }
                };
            })
        ];
    }

    private static Guid? OtherOf(PaymentIntent intent, Guid reader)
    {
        if (intent.PayerUserId != reader)
        {
            return intent.PayerUserId;
        }

        return intent.Payee is { OwnerType: FinancialAccountType.Personal } payee ? payee.OwnerId : null;
    }
}
