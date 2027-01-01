using Diaspora.Application.Abstractions;
using Diaspora.Modules.Financial.Application.Mapping;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.Transactions;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.Wallets;

/// <summary>Reads the caller's transaction history: what they started, and what came into their wallets.</summary>
public sealed class GetTransactionsQueryHandler
    : IQueryHandler<GetTransactionsQuery, IReadOnlyList<TransactionResponse>>
{
    private readonly IFinancialTransactionRepository _transactions;
    private readonly IWalletRepository _wallets;
    private readonly ILedgerEntryRepository _entries;
    private readonly FinancialAuthorizationService _authorization;
    private readonly CurrencyCatalog _currencies;

    public GetTransactionsQueryHandler(
        IFinancialTransactionRepository transactions,
        IWalletRepository wallets,
        ILedgerEntryRepository entries,
        FinancialAuthorizationService authorization,
        CurrencyCatalog currencies)
    {
        _transactions = transactions;
        _wallets = wallets;
        _entries = entries;
        _authorization = authorization;
        _currencies = currencies;
    }

    public async Task<Result<IReadOnlyList<TransactionResponse>>> Handle(
        GetTransactionsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var caller = _authorization.RequireUserId();

        if (caller.IsFailure)
        {
            return Result.Failure<IReadOnlyList<TransactionResponse>>(caller.Error);
        }

        var wallets = (await _wallets.ListByOwnerAsync(caller.Value, cancellationToken))
            .Select(wallet => wallet.Id)
            .ToList();

        var transactions = await _transactions.PageAsync(
            new TransactionQuery
            {
                UserId = caller.Value,
                WalletIds = wallets,
                TransactionType =
                    Enum.TryParse<TransactionType>(query.TransactionType, true, out var kind)
                        ? kind
                        : null,
                From = query.From,
                To = query.To,
                Before = query.Before,
                ExcludeIds = query.ExcludeIds,
                PageSize = query.PageSize
            },
            cancellationToken);

        var facts = await _currencies.AllAsync(cancellationToken);

        var entries = (await _entries.ListByTransactionsAsync(
                [.. transactions.Select(transaction => transaction.Id)], wallets, cancellationToken))
            .ToLookup(entry => entry.TransactionId);

        return Result.Success<IReadOnlyList<TransactionResponse>>(
        [
            .. transactions.Select(transaction => FinancialMapper.ToResponse(
                transaction,
                facts.TryGetValue(transaction.Currency, out var currency) ? currency.Symbol : null,
                entries[transaction.Id]))
        ]);
    }
}
