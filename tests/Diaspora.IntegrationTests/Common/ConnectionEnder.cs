using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// Has the server end the connection that the application is about to use, as it does to all of them when it restarts
/// (26 Dec 2026). It does nothing until a test asks for it, and then once.
/// <para>
/// The application finds out as it would in a deployment: from its driver, at the next statement. Whether that is worth
/// another try is for the strategy it was registered with to say.
/// </para>
/// </summary>
public sealed class ConnectionEnder : DbCommandInterceptor, IDbTransactionInterceptor
{
    private string? _words;
    private string? _saved;
    private string? _address;
    private string? _before;
    private Func<Task>? _meanwhile;
    private DbContext? _saving;
    private int _ended;

    /// <summary>How many connections were ended since a test last asked for it.</summary>
    public int Ended => _ended;

    /// <summary>The next statement with these words in it finds its connection gone.</summary>
    public void EndBefore(string words) => Ask(ref _words, words);

    /// <summary>
    /// The next save with these words in it is carried out, and then its connection is gone. What comes next is EF's own
    /// statement: it lets go of the savepoint it had made for the save, and a failure there is only written to the log.
    /// </summary>
    public void EndAfterSaving(string words) => Ask(ref _saved, words);

    /// <summary>
    /// The next transaction of a request to such an address begins over a connection that is gone, as one that died
    /// while nobody used it is. By its address, because the workers of the host open transactions of their own.
    /// </summary>
    public void EndAtTheTransactionOf(string address) => Ask(ref _address, address);

    /// <summary>
    /// Ends nothing. The next statement with these words in it waits until somebody else has done something, which is
    /// how a test gets in between two steps of a sweep.
    /// </summary>
    public void LetHappenBefore(string words, Func<Task> meanwhile)
    {
        _meanwhile = meanwhile;
        Ask(ref _before, words);
    }

    /// <summary>Forgets what a test asked for and did not reach, so that the next one does not get it.</summary>
    public void EndNothing()
    {
        _words = _saved = _address = _before = null;
        _meanwhile = null;
        _saving = null;
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        await EndIfAskedAsync(command, cancellationToken);

        if (IsAsked(ref _saved, words => command.CommandText.Contains(words, StringComparison.Ordinal)))
        {
            _saving = eventData.Context;
        }

        return result;
    }

    public async ValueTask<InterceptionResult> ReleasingSavepointAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        if (_saving is not null && ReferenceEquals(_saving, eventData.Context))
        {
            _saving = null;
            await EndAsync(transaction.Connection!, cancellationToken);
        }

        return result;
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        await EndIfAskedAsync(command, cancellationToken);

        return result;
    }

    public async ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        var path = new HttpContextAccessor().HttpContext?.Request.Path.Value;

        if (IsAsked(ref _address, address => path?.EndsWith(address, StringComparison.Ordinal) == true))
        {
            await EndAsync(connection, cancellationToken);
        }

        return result;
    }

    private async Task EndIfAskedAsync(DbCommand command, CancellationToken cancellationToken)
    {
        if (IsAsked(ref _before, words => command.CommandText.Contains(words, StringComparison.Ordinal)))
        {
            await _meanwhile!();
        }

        if (IsAsked(ref _words, words => command.CommandText.Contains(words, StringComparison.Ordinal)))
        {
            await EndAsync(command.Connection!, cancellationToken);
        }
    }

    private void Ask(ref string? field, string value)
    {
        _ended = 0;
        Interlocked.Exchange(ref field, value);
    }

    /// <summary>Whether this is the one that was asked for, and the first to come by.</summary>
    private static bool IsAsked(ref string? field, Func<string, bool> isIt) =>
        field is { } asked && isIt(asked) && Interlocked.CompareExchange(ref field, null, asked) == asked;

    /// <summary>From a connection of its own, and it waits until the other one is gone.</summary>
    private async Task EndAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        await using var server = new NpgsqlConnection(PostgresTestDatabase.ConnectionString);
        await server.OpenAsync(cancellationToken);

        await using var end = new NpgsqlCommand("SELECT pg_terminate_backend($1, 5000)", server);
        end.Parameters.Add(new NpgsqlParameter { Value = ((NpgsqlConnection)connection).ProcessID });

        if (await end.ExecuteScalarAsync(cancellationToken) is not true)
        {
            throw new InvalidOperationException("The server did not end the connection.");
        }

        Interlocked.Increment(ref _ended);
    }
}
