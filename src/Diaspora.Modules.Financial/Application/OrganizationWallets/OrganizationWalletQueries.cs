using Diaspora.Application.Abstractions;
using Diaspora.Modules.Financial.Application.Mapping;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.Transactions;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Extensibility.Organizations;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.OrganizationWallets;

/// <summary>What an organization has, for the people who run it.</summary>
[RequirePermission(FinancialPermissions.WalletRead)]
public sealed record GetOrganizationWalletQuery : IQuery<OrganizationWalletResponse>
{
    public required Guid OrganizationId { get; init; }
}

/// <summary>What changed it: who paid, what went back and what was taken out. Cursor-paged.</summary>
[RequirePermission(FinancialPermissions.WalletRead)]
public sealed record GetOrganizationTransactionsQuery : IQuery<IReadOnlyList<OrganizationTransactionResponse>>
{
    public required Guid OrganizationId { get; init; }

    public DateTimeOffset? Before { get; init; }

    public IReadOnlyList<Guid> ExcludeIds { get; init; } = [];

    public int PageSize { get; init; } = Domain.Policies.FinancialLimits.DefaultLedgerPageSize;
}

public sealed class OrganizationWalletQueryHandlers
    : IQueryHandler<GetOrganizationWalletQuery, OrganizationWalletResponse>,
        IQueryHandler<GetOrganizationTransactionsQuery, IReadOnlyList<OrganizationTransactionResponse>>
{
    private readonly IOrganizationMoneyAuthority _organizations;
    private readonly IWalletRepository _wallets;
    private readonly IFinancialTransactionRepository _transactions;
    private readonly ILedgerEntryRepository _entries;
    private readonly PaymentParties _parties;
    private readonly FinancialAuthorizationService _authorization;
    private readonly CurrencyCatalog _currencies;

    public OrganizationWalletQueryHandlers(
        IOrganizationMoneyAuthority organizations,
        IWalletRepository wallets,
        IFinancialTransactionRepository transactions,
        ILedgerEntryRepository entries,
        PaymentParties parties,
        FinancialAuthorizationService authorization,
        CurrencyCatalog currencies)
    {
        _organizations = organizations;
        _wallets = wallets;
        _transactions = transactions;
        _entries = entries;
        _parties = parties;
        _authorization = authorization;
        _currencies = currencies;
    }

    public async Task<Result<OrganizationWalletResponse>> Handle(
        GetOrganizationWalletQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var read = await ReadAsync(query.OrganizationId, cancellationToken);

        if (read.IsFailure)
        {
            return Result.Failure<OrganizationWalletResponse>(read.Error);
        }

        var facts = await _currencies.AllAsync(cancellationToken);
        var refusal = OrganizationWalletRules.WhyNotTakeOut(read.Value);

        return Result.Success(new OrganizationWalletResponse
        {
            OrganizationId = query.OrganizationId,
            Name = read.Value.OrganizationName,
            Wallets =
            [
                .. (await WalletsAsync(query.OrganizationId, cancellationToken))
                    .OrderBy(wallet => wallet.Currency, StringComparer.Ordinal)
                    .Select(wallet => FinancialMapper.ToResponse(
                        wallet, facts.TryGetValue(wallet.Currency, out var currency) ? currency.Symbol : null))
            ],
            CanTakeOut = refusal is null,
            RefusalMessage = refusal?.Description
        });
    }

    public async Task<Result<IReadOnlyList<OrganizationTransactionResponse>>> Handle(
        GetOrganizationTransactionsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var read = await ReadAsync(query.OrganizationId, cancellationToken);

        if (read.IsFailure)
        {
            return Result.Failure<IReadOnlyList<OrganizationTransactionResponse>>(read.Error);
        }

        var wallets = (await WalletsAsync(query.OrganizationId, cancellationToken))
            .Select(wallet => wallet.Id)
            .ToList();

        // Nobody has paid it yet. Without a wallet to ask about, the page below would be everybody's.
        if (wallets.Count == 0)
        {
            return Result.Success<IReadOnlyList<OrganizationTransactionResponse>>([]);
        }

        var transactions = await _transactions.PageAsync(
            new TransactionQuery
            {
                WalletIds = wallets,
                Before = query.Before,
                ExcludeIds = query.ExcludeIds,
                PageSize = query.PageSize
            },
            cancellationToken);

        var facts = await _currencies.AllAsync(cancellationToken);

        var entries = (await _entries.ListByTransactionsAsync(
                [.. transactions.Select(transaction => transaction.Id)], wallets, cancellationToken))
            .ToLookup(entry => entry.TransactionId);

        var people = await _parties.FindPeopleAsync(
            [.. transactions.Select(WhoDidIt).OfType<Guid>()], cancellationToken);

        return Result.Success<IReadOnlyList<OrganizationTransactionResponse>>(
        [
            .. transactions.Select(transaction => new OrganizationTransactionResponse
            {
                Transaction = FinancialMapper.ToResponse(
                    transaction,
                    facts.TryGetValue(transaction.Currency, out var currency) ? currency.Symbol : null,
                    entries[transaction.Id]),
                By = WhoDidIt(transaction) is { } person && people.TryGetValue(person, out var member) ? member : null
            })
        ]);
    }

    private async Task<Result<OrganizationMoneyRights>> ReadAsync(
        Guid organizationId, CancellationToken cancellationToken)
    {
        var caller = _authorization.RequireUserId();

        if (caller.IsFailure)
        {
            return Result.Failure<OrganizationMoneyRights>(caller.Error);
        }

        return await _organizations.FindAsync(organizationId, caller.Value, cancellationToken) is { } rights
            ? Result.Success(rights)
            : Result.Failure<OrganizationMoneyRights>(OrganizationWalletRules.NotFound);
    }

    private async Task<IReadOnlyList<Wallet>> WalletsAsync(Guid organizationId, CancellationToken cancellationToken) =>
    [
        .. (await _wallets.ListByOwnerAsync(organizationId, cancellationToken))
            .Where(wallet => wallet.OwnerType == FinancialAccountType.Organization
                && wallet.WalletType == WalletType.Primary)
    ];

    /// <summary>Whoever gave money back can be staff, so of those it is not said.</summary>
    private static Guid? WhoDidIt(FinancialTransaction transaction) =>
        transaction.TransactionType is TransactionType.DirectPayment or TransactionType.InternalTransfer
            ? transaction.InitiatedByUserId
            : null;
}
