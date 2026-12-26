using System.Data.Common;
using Diaspora.Domain.Abstractions;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Diaspora.Persistence.Transactions;

/// <summary>
/// Keeps what runs inside a transaction from going on without it (26 Dec 2026).
/// <para>
/// When a connection is lost, the database rolls its transaction back. EF's next question opens another
/// connection and forgets that there was a transaction, and from there on every write is committed by
/// itself: a comment is there for good, while its request fails and is sent again.
/// </para>
/// <para>
/// Whoever lets the failure through never gets that far. Many do not, because what they had asked for was
/// not worth failing a request over. And EF itself does not: when the connection goes after a save has
/// written its rows, and before EF has released the savepoint it made for them, that is a line in the log
/// and the save is a success. So it is asked here, where every connection is opened, and not of each of
/// them.
/// </para>
/// </summary>
internal sealed class TransactionConnectionGuard : DbConnectionInterceptor
{
    private bool _holds;

    /// <summary>From here on the connection is the transaction's, and no other is opened.</summary>
    internal void Hold() => _holds = true;

    /// <summary>The work is over. Whatever comes next may open one.</summary>
    internal void LetGo() => _holds = false;

    public override InterceptionResult ConnectionOpening(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
        _holds ? throw Refusal() : result;

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default) =>
        _holds ? throw Refusal() : ValueTask.FromResult(result);

    /// <summary>What the work is answered with. <paramref name="cause"/>, where the driver noticed first.</summary>
    internal static TransientTransactionFailureException Refusal(Exception? cause = null)
    {
        const string message =
            "The connection was lost while a transaction was running, and the work went on. It was stopped: " +
            "what it wrote from there on would have been committed without the rest. Nothing was committed. " +
            "Retry the request.";

        return cause is null
            ? new TransientTransactionFailureException(message)
            : new TransientTransactionFailureException(message, cause);
    }
}
