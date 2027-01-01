using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Mapping;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.Transactions;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Extensibility.Organizations;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using FluentValidation;

namespace Diaspora.Modules.Financial.Application.OrganizationWallets;

/// <summary>
/// Moves money from an organization's wallet into the caller's own, from where they can take it to a bank
/// (1 Jan 2027). Everybody else who runs the organization is told.
/// </summary>
[RequirePermission(FinancialPermissions.PaymentsManage)]
[Transactional(Reason = "The money leaves one wallet and reaches the other, or neither happens.")]
[Auditable(Action = "financial.organization_wallet.take_out")]
public sealed record TakeOutOfOrganizationWalletCommand : ICommand<TransactionResponse>
{
    public required Guid OrganizationId { get; init; }

    public required decimal Amount { get; init; }

    public required string Currency { get; init; }

    public required Guid IdempotencyKey { get; init; }
}

public sealed class TakeOutOfOrganizationWalletCommandValidator
    : AbstractValidator<TakeOutOfOrganizationWalletCommand>
{
    public TakeOutOfOrganizationWalletCommandValidator()
    {
        RuleFor(command => command.OrganizationId).NotEmpty();
        RuleFor(command => command.Amount).GreaterThan(0m);

        RuleFor(command => command.Currency)
            .NotEmpty()
            .Length(3)
            .WithMessage("A currency is three ISO 4217 letters.");

        RuleFor(command => command.IdempotencyKey)
            .NotEmpty()
            .WithMessage("This needs a key, so that sending it twice moves the money once.");
    }
}

public sealed class TakeOutOfOrganizationWalletCommandHandler
    : ICommandHandler<TakeOutOfOrganizationWalletCommand, TransactionResponse>
{
    private readonly IOrganizationMoneyAuthority _organizations;
    private readonly IFinancialAccountRepository _accounts;
    private readonly IWalletRepository _wallets;
    private readonly IFinancialTransactionRepository _transactions;
    private readonly FinancialIdentityService _identities;
    private readonly ILedgerPostingService _ledger;
    private readonly PaymentParties _parties;
    private readonly FinancialAuthorizationService _authorization;
    private readonly CurrencyCatalog _currencies;
    private readonly IClock _clock;
    private readonly IUnitOfWork _unitOfWork;

    public TakeOutOfOrganizationWalletCommandHandler(
        IOrganizationMoneyAuthority organizations,
        IFinancialAccountRepository accounts,
        IWalletRepository wallets,
        IFinancialTransactionRepository transactions,
        FinancialIdentityService identities,
        ILedgerPostingService ledger,
        PaymentParties parties,
        FinancialAuthorizationService authorization,
        CurrencyCatalog currencies,
        IClock clock,
        IUnitOfWork unitOfWork)
    {
        _organizations = organizations;
        _accounts = accounts;
        _wallets = wallets;
        _transactions = transactions;
        _identities = identities;
        _ledger = ledger;
        _parties = parties;
        _authorization = authorization;
        _currencies = currencies;
        _clock = clock;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<TransactionResponse>> Handle(
        TakeOutOfOrganizationWalletCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var caller = _authorization.RequireUserId();

        if (caller.IsFailure)
        {
            return Result.Failure<TransactionResponse>(caller.Error);
        }

        if (await _organizations.FindAsync(command.OrganizationId, caller.Value, cancellationToken) is not { } rights)
        {
            return Result.Failure<TransactionResponse>(OrganizationWalletRules.NotFound);
        }

        var reference = $"organization-take-out:{command.IdempotencyKey:N}";

        if (await _transactions.FindByReferenceAsync(reference, cancellationToken) is { } earlier)
        {
            return earlier.InitiatedByUserId == caller.Value && earlier.SubjectId == command.OrganizationId
                ? await DescribeAsync(earlier, cancellationToken)
                : Result.Failure<TransactionResponse>(Error.Conflict(
                    FinancialErrorCodes.OrganizationWalletKeyReused, "That key belongs to something else."));
        }

        if (OrganizationWalletRules.WhyNotTakeOut(rights) is { } refusal)
        {
            return Result.Failure<TransactionResponse>(refusal);
        }

        if (!await _currencies.IsSupportedAsync(command.Currency, cancellationToken))
        {
            return Result.Failure<TransactionResponse>(Error.Validation(
                FinancialErrorCodes.CurrencyNotSupported, $"'{command.Currency}' is not a currency this deployment uses."));
        }

        var facts = await _currencies.FactsAsync(command.Currency, cancellationToken);
        var amount = Money.FromAmount(command.Amount, facts.Code, facts.Exponent);

        if (amount.IsZero)
        {
            return Result.Failure<TransactionResponse>(Error.Validation(
                FinancialErrorCodes.AmountInvalid, "That is less than the smallest coin of its currency."));
        }

        var from = await FromAsync(command.OrganizationId, amount, cancellationToken);

        if (from.IsFailure)
        {
            return Result.Failure<TransactionResponse>(from.Error);
        }

        var to = await ToAsync(caller.Value, amount, cancellationToken);

        if (to.IsFailure)
        {
            return Result.Failure<TransactionResponse>(to.Error);
        }

        var posting = await _ledger.PostAsync(
            new LedgerPostingRequest
            {
                TransactionType = TransactionType.InternalTransfer,
                Amount = amount,
                Description = $"From the wallet of {rights.OrganizationName}",
                Audit = AuditStamp.Create(
                    FinancialActor.Member(caller.Value), FinancialSource.Api, "An owner moved it into their own wallet."),
                Legs =
                [
                    Leg(from.Value, LedgerDirection.Debit, amount),
                    Leg(to.Value, LedgerDirection.Credit, amount)
                ],
                Subject = SubjectReference.Create(MonetizationSubjectType.Organization, command.OrganizationId),
                InitiatedByUserId = caller.Value,
                Reference = reference
            },
            cancellationToken);

        if (posting.IsFailure)
        {
            return Result.Failure<TransactionResponse>(posting.Error);
        }

        var moved = posting.Value.Transaction;

        await _parties.TellOrganizationAsync(
            command.OrganizationId,
            new OrganizationMoneyNews(
                OrganizationWalletNoticeKinds.TakenOut, moved.Id.Value, amount, Text: null, _clock.UtcNow, caller.Value),
            cancellationToken);

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        // Sent twice at once, and the other one was quicker. Sent again, this one finds it made.
        catch (DuplicateRecordException exception)
        {
            throw new ConcurrencyConflictException("This is being taken out already. Try again.", exception);
        }

        return await DescribeAsync(moved, cancellationToken);
    }

    private async Task<Result<Wallet>> FromAsync(
        Guid organizationId, Money amount, CancellationToken cancellationToken)
    {
        var account = await _accounts.FindByOwnerAsync(
            organizationId, FinancialAccountType.Organization, cancellationToken);

        var wallet = account is null
            ? null
            : await _wallets.FindByAccountAsync(account.Id, WalletType.Primary, amount.Currency, cancellationToken);

        if (wallet is null)
        {
            return Result.Failure<Wallet>(NotEnough(Money.FromMinorUnits(0, amount.Currency, amount.Exponent)));
        }

        if (wallet.Status != WalletStatus.Active || !DirectPaymentTerms.MayMoveMoney(account!))
        {
            return Result.Failure<Wallet>(Error.Conflict(
                FinancialErrorCodes.WalletFrozen, "Money cannot be taken out of this wallet at the moment."));
        }

        return wallet.CanDebit(amount)
            ? Result.Success(wallet)
            : Result.Failure<Wallet>(NotEnough(wallet.Available));
    }

    private async Task<Result<Wallet>> ToAsync(Guid userId, Money amount, CancellationToken cancellationToken)
    {
        var account = await _identities.GetOrCreateAsync(
            userId, FinancialAccountType.Personal, amount.Currency, cancellationToken: cancellationToken);

        return DirectPaymentTerms.MayMoveMoney(account)
            && await _identities.PrimaryWalletAsync(account, amount.Currency, cancellationToken)
                is { Status: WalletStatus.Active } wallet
            ? Result.Success(wallet)
            : Result.Failure<Wallet>(Error.Conflict(
                FinancialErrorCodes.AccountRestricted, "Your own wallet cannot take money in at the moment."));
    }

    private static Error NotEnough(Money left) => Error.Conflict(
        FinancialErrorCodes.InsufficientFunds, $"There is {left} in this wallet.");

    private static LedgerPostingLeg Leg(Wallet wallet, LedgerDirection direction, Money amount) =>
        new()
        {
            WalletId = wallet.Id,
            Direction = direction,
            Amount = amount,
            EntryType = LedgerEntryType.InternalTransfer
        };

    private async Task<Result<TransactionResponse>> DescribeAsync(
        FinancialTransaction transaction, CancellationToken cancellationToken) =>
        Result.Success(FinancialMapper.ToResponse(
            transaction, await _currencies.SymbolAsync(transaction.Currency, cancellationToken)));
}
