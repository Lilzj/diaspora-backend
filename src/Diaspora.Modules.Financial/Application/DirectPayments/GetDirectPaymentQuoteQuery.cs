using Diaspora.Application.Abstractions;
using Diaspora.Modules.Financial.Application.Mapping;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.DirectPayments;

/// <summary>What the caller would pay for something, and what stands in the way.</summary>
[RequirePermission(FinancialPermissions.PaymentsRead)]
public sealed record GetDirectPaymentQuoteQuery : IQuery<DirectPaymentQuoteResponse>
{
    public required string SubjectType { get; init; }

    public required Guid SubjectId { get; init; }
}

public sealed class GetDirectPaymentQuoteQueryHandler
    : IQueryHandler<GetDirectPaymentQuoteQuery, DirectPaymentQuoteResponse>
{
    private readonly DirectPaymentTerms _terms;
    private readonly IPaymentIntentRepository _intents;
    private readonly IFinancialAccountRepository _accounts;
    private readonly IWalletRepository _wallets;
    private readonly FinancialAuthorizationService _authorization;
    private readonly CurrencyCatalog _currencies;

    public GetDirectPaymentQuoteQueryHandler(
        DirectPaymentTerms terms,
        IPaymentIntentRepository intents,
        IFinancialAccountRepository accounts,
        IWalletRepository wallets,
        FinancialAuthorizationService authorization,
        CurrencyCatalog currencies)
    {
        _terms = terms;
        _intents = intents;
        _accounts = accounts;
        _wallets = wallets;
        _authorization = authorization;
        _currencies = currencies;
    }

    public async Task<Result<DirectPaymentQuoteResponse>> Handle(
        GetDirectPaymentQuoteQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var caller = _authorization.RequireUserId();

        if (caller.IsFailure)
        {
            return Result.Failure<DirectPaymentQuoteResponse>(caller.Error);
        }

        var read = await _terms.ReadAsync(query.SubjectType, query.SubjectId, cancellationToken);

        if (read.IsFailure)
        {
            return Result.Failure<DirectPaymentQuoteResponse>(read.Error);
        }

        var offer = read.Value;

        var refusal = await _terms.WhyNotAsync(offer, caller.Value, cancellationToken)
            ?? await _terms.WhyNoPlaceAsync(offer, caller.Value, cancellationToken);

        var payment = await _intents.FindStandingDirectPaymentAsync(
            caller.Value, offer.Reference, offer.Subject.OfferedSince, cancellationToken);

        var symbols = await _currencies.AllAsync(cancellationToken);
        var balance = offer.Price is { } price ? await BalanceAsync(caller.Value, price, cancellationToken) : null;

        return Result.Success(new DirectPaymentQuoteResponse
        {
            SubjectType = offer.Reference.SubjectType.ToString(),
            SubjectId = offer.Reference.SubjectId,
            Description = offer.Subject.Description,
            PayeeUserId = offer.Subject.PayeeOrganizationId is null ? offer.Subject.PayeeUserId : null,
            PayeeOrganizationId = offer.Subject.PayeeOrganizationId,
            Price = Describe(offer.Price),
            Balance = Describe(balance),
            Shortfall = Describe(Shortfall(offer.Price, balance)),
            CanPay = refusal is null,
            RefusalCode = refusal?.Code,
            RefusalMessage = refusal?.Description,
            Payment = payment is null ? null : FinancialMapper.ToResponse(payment, Symbol(payment.Currency))
        });

        MoneyResponse? Describe(Money? money) =>
            money is null ? null : FinancialMapper.ToResponse(money, Symbol(money.Currency));

        string? Symbol(string currency) => symbols.TryGetValue(currency, out var facts) ? facts.Symbol : null;
    }

    private async Task<Money> BalanceAsync(Guid userId, Money price, CancellationToken cancellationToken)
    {
        var account = await _accounts.FindByOwnerAsync(userId, FinancialAccountType.Personal, cancellationToken);

        var wallet = account is null
            ? null
            : await _wallets.FindByAccountAsync(account.Id, WalletType.Primary, price.Currency, cancellationToken);

        return Money.FromMinorUnits(wallet?.AvailableMinorUnits ?? 0, price.Currency, price.Exponent);
    }

    private static Money? Shortfall(Money? price, Money? balance) =>
        price is not null && balance is not null && price.MinorUnits > balance.MinorUnits
            ? Money.FromMinorUnits(price.MinorUnits - balance.MinorUnits, price.Currency, price.Exponent)
            : null;
}
