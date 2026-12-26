using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Diaspora.UnitTests.Persistence.Transactions;

/// <summary>
/// Loses the connection at a statement: it does not reach the database, and the transaction it was in is rolled back
/// (26 Dec 2026).
/// <para>
/// Throwing in the test's own operation, beside the save, looks the same from the outside. It misses what a save has
/// already done by the time its first row is on the way.
/// </para>
/// </summary>
public sealed class StatementFaultInterceptor : DbCommandInterceptor
{
    private readonly TransactionFaultInjector _injector;

    public StatementFaultInterceptor(TransactionFaultInjector injector)
    {
        _injector = injector;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        _injector.ThrowIfFailingAt(command.CommandText);

        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (TransactionFaultInjector.IsReceipt(command.CommandText))
        {
            _injector.Receipts.Add(command.Parameters[0].Value);
        }

        _injector.ThrowIfFailingAt(command.CommandText);

        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }
}
