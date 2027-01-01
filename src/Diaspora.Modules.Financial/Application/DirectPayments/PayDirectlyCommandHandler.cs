using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Financial.V1.Payments;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Mapping;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Observability;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.DirectPayments;

/// <summary>
/// Takes the money out of one wallet, puts it into the other and has what was paid for handed over, in one transaction.
/// <para>
/// <b>Nothing is saved before all of it is done.</b> A payment that is refused leaves no trace, so the same key can be
/// used again once the balance is high enough.
/// </para>
/// <para>
/// <b>What was paid for is handed over last.</b> That is where two buyers of the last item meet, and it is the only step
/// that writes to the database by itself.
/// </para>
/// </summary>
public sealed class PayDirectlyCommandHandler : ICommandHandler<PayDirectlyCommand, PaymentIntentResponse>
{
    private readonly DirectPaymentTerms _terms;
    private readonly PaymentScreening _screening;
    private readonly PaymentProcessor _payments;
    private readonly IPaymentIntentRepository _intents;
    private readonly FinancialIdentityService _identities;
    private readonly FinancialAuthorizationService _authorization;
    private readonly CurrencyCatalog _currencies;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;
    private readonly IUnitOfWork _unitOfWork;

    public PayDirectlyCommandHandler(
        DirectPaymentTerms terms,
        PaymentScreening screening,
        PaymentProcessor payments,
        IPaymentIntentRepository intents,
        FinancialIdentityService identities,
        FinancialAuthorizationService authorization,
        CurrencyCatalog currencies,
        IGuidGenerator guids,
        IClock clock,
        IUnitOfWork unitOfWork)
    {
        _terms = terms;
        _screening = screening;
        _payments = payments;
        _intents = intents;
        _identities = identities;
        _authorization = authorization;
        _currencies = currencies;
        _guids = guids;
        _clock = clock;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<PaymentIntentResponse>> Handle(
        PayDirectlyCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var caller = _authorization.RequireUserId();

        if (caller.IsFailure)
        {
            return Result.Failure<PaymentIntentResponse>(caller.Error);
        }

        var payer = caller.Value;

        if (await _intents.FindByIdempotencyKeyAsync(payer, command.IdempotencyKey, cancellationToken) is { } earlier)
        {
            return await AnswerAgainAsync(earlier, command, cancellationToken);
        }

        var read = await _terms.ReadAsync(command.SubjectType, command.SubjectId, cancellationToken);

        if (read.IsFailure)
        {
            return Result.Failure<PaymentIntentResponse>(read.Error);
        }

        var offer = read.Value;

        if (await _terms.WhyNotAsync(offer, payer, cancellationToken) is { } refusal)
        {
            return Result.Failure<PaymentIntentResponse>(refusal);
        }

        var price = offer.Price!;

        if (!IsWhatTheyWereShown(command, price))
        {
            return Result.Failure<PaymentIntentResponse>(Error.Conflict(
                FinancialErrorCodes.DirectPaymentPriceChanged,
                $"The price has changed. It is {price} now, and you have not been charged."));
        }

        var screened = await _screening.CheckAsync(
            payer, price, PaymentMethodKind.Wallet, offer.Reference, countryCode: null, cancellationToken);

        if (screened.IsFailure)
        {
            return Result.Failure<PaymentIntentResponse>(screened.Error);
        }

        // The wallet before the places. See WhyNoPlaceAsync.
        if (await PayeeAsync(offer, price, cancellationToken) is not { } payee)
        {
            return Result.Failure<PaymentIntentResponse>(DirectPaymentTerms.PayeeUnavailable);
        }

        if (await _terms.WhyNoPlaceAsync(offer, payer, cancellationToken) is { } noPlace)
        {
            return Result.Failure<PaymentIntentResponse>(noPlace);
        }

        var account = await _identities.GetOrCreateAsync(
            payer, FinancialAccountType.Personal, price.Currency, cancellationToken: cancellationToken);

        var intent = PaymentIntent.Create(
            PaymentIntentId.From(_guids.NewSequentialGuid()),
            payer,
            account.Id,
            price,
            PaymentMethodKind.Wallet,
            offer.Subject.Description,
            _clock.UtcNow,
            offer.Reference,
            command.IdempotencyKey,
            purpose: PaymentPurpose.DirectPayment,
            payee: payee);

        _intents.Add(intent);

        var paid = await _payments.AuthorizeAsync(intent, cancellationToken: cancellationToken);

        if (paid.IsFailure)
        {
            return Result.Failure<PaymentIntentResponse>(paid.Error);
        }

        if (intent.Status != PaymentIntentStatus.Captured)
        {
            return Result.Failure<PaymentIntentResponse>(Error.Conflict(
                FinancialErrorCodes.InsufficientFunds,
                $"There is not enough in your wallet for this. It costs {price}."));
        }

        var settled = await offer.Source.SettleAsync(
            new SubjectPayment(
                offer.Reference.SubjectId,
                intent.Id.Value,
                payer,
                new PayablePrice(price.Amount, price.Currency),
                _clock.UtcNow),
            cancellationToken);

        // It was there when this began, so somebody else has it now. They read what everybody after them reads, and not
        // how the module that sells it says so.
        if (settled.IsFailure)
        {
            return Result.Failure<PaymentIntentResponse>(DirectPaymentTerms.SubjectOver);
        }

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        // Another request wrote one of these rows first: this same payment, sent twice, or somebody else's that opened
        // the wallet of a seller who had none. Neither is a duplicate to whoever pays. Nothing was done for them, and
        // the same request works the next time.
        catch (DuplicateRecordException exception)
        {
            throw new ConcurrencyConflictException("Another payment was quicker. Try again.", exception);
        }

        FinancialTelemetry.WalletMovements.Add(
            1,
            new KeyValuePair<string, object?>("operation", "direct_payment"),
            new KeyValuePair<string, object?>("outcome", "completed"));

        return Result.Success(FinancialMapper.ToResponse(
            intent, await _currencies.SymbolAsync(price.Currency, cancellationToken)));
    }

    /// <summary>A payment that was sent twice was made once. Its key with something else is a mistake.</summary>
    private async Task<Result<PaymentIntentResponse>> AnswerAgainAsync(
        PaymentIntent earlier, PayDirectlyCommand command, CancellationToken cancellationToken)
    {
        if (earlier.Purpose != PaymentPurpose.DirectPayment
            || earlier.SubjectId != command.SubjectId
            || !string.Equals(earlier.SubjectType?.ToString(), command.SubjectType, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure<PaymentIntentResponse>(Error.Conflict(
                FinancialErrorCodes.DirectPaymentKeyReused, "That key belongs to another payment."));
        }

        return Result.Success(FinancialMapper.ToResponse(
            earlier, await _currencies.SymbolAsync(earlier.Currency, cancellationToken)));
    }

    private static bool IsWhatTheyWereShown(PayDirectlyCommand command, Money price) =>
        string.Equals(Money.NormalizeCurrency(command.Currency), price.Currency, StringComparison.Ordinal)
        && Money.FromAmount(command.Amount, price.Currency, price.Exponent) == price;

    /// <summary>Whoever gets the money, with a wallet to get it in, or null when they have gone.</summary>
    private async Task<PaymentPayee?> PayeeAsync(
        DirectPaymentOffer offer, Money price, CancellationToken cancellationToken)
    {
        var account = await _identities.TryGetOrCreateAsync(
            offer.Subject.PayeeUserId,
            FinancialAccountType.Personal,
            price.Currency,
            cancellationToken: cancellationToken);

        return account is not null
            && await _identities.PrimaryWalletAsync(account, price.Currency, cancellationToken)
                is { Status: WalletStatus.Active }
            ? new PaymentPayee(account.Id, account.OwnerId, account.AccountType)
            : null;
    }
}
