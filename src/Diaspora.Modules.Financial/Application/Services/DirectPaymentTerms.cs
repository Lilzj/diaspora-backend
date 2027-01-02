using Diaspora.Contracts.Authorization;
using Diaspora.Contracts.Financial.V1.Payments;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Options;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.Financial.Application.Services;

/// <summary>
/// What a member pays another member for something, and whether they can now (owner, 1 Jan 2027).
/// <para>
/// The module that owns the thing says what it costs, whose it is and whether it can be had. The rest is asked here, and
/// the same is asked for the page that shows the price and for the payment itself. So a page that offers to pay is not
/// answered with a refusal, unless something changed in between.
/// </para>
/// <para>Nothing here writes. The page is a read, and a read opens no wallets.</para>
/// </summary>
public sealed class DirectPaymentTerms
{
    private readonly Dictionary<string, IPayableSubjectSource> _sources;
    private readonly IPaymentIntentRepository _intents;
    private readonly IFinancialAccountRepository _accounts;
    private readonly IWalletRepository _wallets;
    private readonly FinancialAuthorizationService _authorization;
    private readonly CurrencyCatalog _currencies;
    private readonly FinancialOptions _options;

    public DirectPaymentTerms(
        IEnumerable<IPayableSubjectSource> sources,
        IPaymentIntentRepository intents,
        IFinancialAccountRepository accounts,
        IWalletRepository wallets,
        FinancialAuthorizationService authorization,
        CurrencyCatalog currencies,
        IOptions<FinancialOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _sources = sources.ToDictionary(source => source.SubjectType, StringComparer.Ordinal);
        _intents = intents;
        _accounts = accounts;
        _wallets = wallets;
        _authorization = authorization;
        _currencies = currencies;
        _options = options.Value;
    }

    /// <summary>Whether this is a kind of thing that members pay each other for.</summary>
    public bool IsFor(MonetizationSubjectType subjectType) => _sources.ContainsKey(subjectType.ToString());

    /// <summary>One thing that can be paid for, as the caller sees it, or a failure when there is none for them.</summary>
    public async Task<Result<DirectPaymentOffer>> ReadAsync(
        string? subjectType, Guid subjectId, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<MonetizationSubjectType>(subjectType, ignoreCase: true, out var type)
            || !_sources.TryGetValue(type.ToString(), out var source))
        {
            return Result.Failure<DirectPaymentOffer>(Error.Validation(
                FinancialErrorCodes.SubjectInvalid, $"'{subjectType}' is not something that members pay each other for."));
        }

        if (subjectId == Guid.Empty || await source.DescribeAsync(subjectId, cancellationToken) is not { } subject)
        {
            return Result.Failure<DirectPaymentOffer>(Error.NotFound(
                FinancialErrorCodes.DirectPaymentSubjectNotFound, "This is not here any more."));
        }

        return Result.Success(new DirectPaymentOffer(
            source, SubjectReference.Create(type, subjectId), subject, await PriceAsync(subject, cancellationToken)));
    }

    /// <summary>Why a member cannot pay for it, or null when nothing but their balance can stand in the way.</summary>
    public async Task<Error?> WhyNotAsync(
        DirectPaymentOffer offer, Guid payerUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(offer);

        if (offer.PayeeType == FinancialAccountType.Personal && offer.PayeeId == payerUserId)
        {
            return Error.Conflict(
                FinancialErrorCodes.DirectPaymentOwnSubject, "This is yours, so there is nobody to pay.");
        }

        if (offer.Price is not { } price)
        {
            return Error.Conflict(
                FinancialErrorCodes.DirectPaymentNoPrice, "This has no price that you can pay here.");
        }

        if (!_options.EnableDirectPayments)
        {
            return Error.ServiceUnavailable(
                FinancialErrorCodes.DirectPaymentNotNow, "Members cannot pay each other at the moment.");
        }

        return offer.Subject.Standing switch
        {
            PayableStanding.Over => SubjectOver,
            PayableStanding.Open => await WhyNotPayerAsync(payerUserId, price, cancellationToken)
                ?? await WhyNotPayeeAsync(offer, price, cancellationToken),
            PayableStanding.PlaceFirst => Error.Conflict(
                FinancialErrorCodes.DirectPaymentPlaceFirst, "You need a place first. Say that you are going, then pay."),
            _ => Error.Conflict(
                FinancialErrorCodes.DirectPaymentNotNow, "This cannot be paid for at the moment.")
        };
    }

    /// <summary>
    /// Why there is no place for one more payment, or null when there is.
    /// <para>
    /// <b>A payment asks this after it has read the wallet that it goes into.</b> Two people who pay for the last place at
    /// the same moment both count none before them. They also both add to that wallet, and the second of them is refused
    /// there.
    /// </para>
    /// </summary>
    public async Task<Error?> WhyNoPlaceAsync(
        DirectPaymentOffer offer, Guid payerUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(offer);

        if (offer.Subject.OncePerPayer
            && await _intents.FindStandingDirectPaymentAsync(
                payerUserId, offer.Reference, offer.Subject.OfferedSince, cancellationToken) is not null)
        {
            return Error.Conflict(FinancialErrorCodes.DirectPaymentAlreadyPaid, "You have paid for this already.");
        }

        return offer.Subject.Places is { } places
            && await _intents.CountStandingDirectPaymentsAsync(
                offer.Reference, offer.Subject.OfferedSince, cancellationToken) >= places
            ? Error.Conflict(
                FinancialErrorCodes.DirectPaymentNoPlacesLeft, "Somebody else has paid for this already.")
            : null;
    }

    private async Task<Error?> WhyNotPayerAsync(Guid payerUserId, Money price, CancellationToken cancellationToken)
    {
        if (!_authorization.Has(FinancialPermissions.PaymentsManage))
        {
            return Error.Forbidden(
                FinancialErrorCodes.AccountNotEligible,
                _authorization.Tier < AccessTier.Verified
                    ? "Verify your account first. Then you can pay here."
                    : "Your account cannot make payments at the moment.");
        }

        var account = await _accounts.FindByOwnerAsync(payerUserId, FinancialAccountType.Personal, cancellationToken);

        if (account is null)
        {
            return null;
        }

        if (!MayMoveMoney(account))
        {
            return Error.Forbidden(
                FinancialErrorCodes.AccountRestricted,
                account.RestrictionReason ?? "Your account cannot make payments at the moment.");
        }

        return await WalletAsync(account, price, cancellationToken) is { Status: not WalletStatus.Active }
            ? Error.Conflict(FinancialErrorCodes.WalletFrozen, "Your wallet cannot be paid from at the moment.")
            : null;
    }

    /// <summary>
    /// A wallet that staff have frozen still takes money in, so that a refund can reach it. Nobody is to pay into one:
    /// they could not get it back.
    /// </summary>
    private async Task<Error?> WhyNotPayeeAsync(
        DirectPaymentOffer offer, Money price, CancellationToken cancellationToken)
    {
        var account = await _accounts.FindByOwnerAsync(offer.PayeeId, offer.PayeeType, cancellationToken);

        return account is not null
            && (!MayMoveMoney(account)
                || await WalletAsync(account, price, cancellationToken) is { Status: not WalletStatus.Active })
            ? PayeeUnavailable
            : null;
    }

    /// <summary>It is sold, let or taken down.</summary>
    public static Error SubjectOver => Error.Conflict(
        FinancialErrorCodes.DirectPaymentSubjectOver, "This is not on offer any more.");

    /// <summary>Says nothing about why, which is between them and Diaspora.</summary>
    public static Error PayeeUnavailable => Error.Conflict(
        FinancialErrorCodes.DirectPaymentPayeeUnavailable, "Whoever offers this cannot be paid here at the moment.");

    /// <summary>
    /// An account that waits for its first check is not held back from anything but taking money out.
    /// </summary>
    public static bool MayMoveMoney(FinancialAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);

        return account.Status is FinancialAccountStatus.Active or FinancialAccountStatus.Pending;
    }

    private Task<Wallet?> WalletAsync(FinancialAccount account, Money price, CancellationToken cancellationToken) =>
        _wallets.FindByAccountAsync(account.Id, WalletType.Primary, price.Currency, cancellationToken);

    private async Task<Money?> PriceAsync(PayableSubject subject, CancellationToken cancellationToken)
    {
        if (subject.Price is not { Amount: > 0 } price
            || !await _currencies.IsSupportedAsync(price.Currency, cancellationToken))
        {
            return null;
        }

        var facts = await _currencies.FactsAsync(price.Currency, cancellationToken);
        var amount = Money.FromAmount(price.Amount, facts.Code, facts.Exponent);

        return amount.IsZero ? null : amount;
    }
}

/// <summary>Something that can be paid for, with whoever answers for it.</summary>
/// <param name="Price">What one payment for it is, or null when it has no price that is paid here.</param>
public sealed record DirectPaymentOffer(
    IPayableSubjectSource Source, SubjectReference Reference, PayableSubject Subject, Money? Price)
{
    /// <summary>Whoever gets the money, by the kind of account they have.</summary>
    public FinancialAccountType PayeeType =>
        Subject.PayeeOrganizationId is null ? FinancialAccountType.Personal : FinancialAccountType.Organization;

    public Guid PayeeId => Subject.PayeeOrganizationId ?? Subject.PayeeUserId;
}
