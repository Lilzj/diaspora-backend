using System.Data.Common;

namespace Diaspora.UnitTests.Persistence.Transactions;

/// <summary>
/// Decides, per attempt, where a transaction is going to fail.
/// <para>
/// Shared between the test execution strategy, the commit interceptor and the test itself, so a
/// test can say "fail the first commit acknowledgement, then succeed" and get exactly that. Every
/// failure mode B1.0.2 must survive is expressible here, which is what makes the failure-injection
/// suite deterministic rather than a race with a real database.
/// </para>
/// </summary>
public sealed class TransactionFaultInjector
{
    private int _failOperationsBeforeSave;
    private int _failOperationsAfterSave;
    private int _failCommitAcknowledgements;
    private bool _failCommit;
    private int _failStatements;
    private int _failAtWrite;
    private string? _loseDeadlock;
    private bool _failRelease;

    /// <summary>How many times the commit interceptor let a commit through and then threw.</summary>
    public int AcknowledgementFailures { get; private set; }

    /// <summary>How many statements the connection, or a deadlock, was lost at.</summary>
    public int StatementFailures { get; private set; }

    /// <summary>The id of every receipt that was on its way to the database, whether it got there or not.</summary>
    public List<object?> Receipts { get; } = [];

    /// <summary>
    /// Lose the connection at the next statement, whatever it is. That is how one that died while nobody used it is
    /// found: beginning a transaction sends nothing, so the first statement in it is the first to know.
    /// </summary>
    public TransactionFaultInjector FailNextStatement(int times = 1)
    {
        _failStatements = times;
        return this;
    }

    /// <summary>
    /// Lose the connection while a row is being written: the <paramref name="nth"/> from now on, not counting the
    /// transaction's own receipt.
    /// </summary>
    public TransactionFaultInjector FailWrite(int nth = 1)
    {
        _failAtWrite = nth;
        return this;
    }

    /// <summary>
    /// Lose a deadlock while a row is being written: another transaction waits for this one and this one for it, and the
    /// database ends this one. The connection is as good as before.
    /// </summary>
    public TransactionFaultInjector LoseDeadlockAtWrite(int nth = 1, string sqlState = DeadlockTestException.Deadlock)
    {
        _failAtWrite = nth;
        _loseDeadlock = sqlState;
        return this;
    }

    /// <summary>
    /// Fail inside the operation before anything is written. It has begun, and what it has done by then is not known
    /// to anybody else, so it is not run again.
    /// </summary>
    public TransactionFaultInjector FailBeforeSave(int times = 1)
    {
        _failOperationsBeforeSave = times;
        return this;
    }

    /// <summary>
    /// Fail inside the operation after a save has been accepted. A replay would run against a
    /// change tracker that no longer holds the work, which is the hazard the guard exists for.
    /// </summary>
    public TransactionFaultInjector FailAfterSave(int times = 1)
    {
        _failOperationsAfterSave = times;
        return this;
    }

    /// <summary>
    /// Lose the connection when the next save has written its rows and EF lets go of the savepoint it had made for them.
    /// EF writes that to its log and calls the save a success.
    /// </summary>
    public TransactionFaultInjector FailRelease()
    {
        _failRelease = true;
        return this;
    }

    /// <summary>Lose the connection before the next commit reaches the database, so that nothing is committed.</summary>
    public TransactionFaultInjector FailCommit()
    {
        _failCommit = true;
        return this;
    }

    /// <summary>
    /// Let the commit reach the database and succeed, then fail as though the acknowledgement was
    /// lost on the way back. The single scenario <c>verifySucceeded: null</c> could not survive.
    /// </summary>
    public TransactionFaultInjector FailCommitAcknowledgement(int times = 1)
    {
        _failCommitAcknowledgements = times;
        return this;
    }

    internal void ThrowIfFailingAt(DbCommand statement)
    {
        if (_failStatements > 0)
        {
            _failStatements--;
        }
        else if (_failAtWrite == 0 || !IsWrite(statement.CommandText) || --_failAtWrite > 0)
        {
            return;
        }

        StatementFailures++;

        if (_loseDeadlock is { } sqlState)
        {
            _loseDeadlock = null;
            throw new DeadlockTestException(sqlState);
        }

        throw Lost(statement.Connection, "at a statement");
    }

    internal void ThrowIfFailingRelease(DbTransaction transaction)
    {
        if (_failRelease)
        {
            _failRelease = false;
            throw Lost(transaction.Connection, "after a save");
        }
    }

    internal static bool IsReceipt(string statement) =>
        statement.StartsWith("INSERT", StringComparison.Ordinal)
        && statement.Contains("transaction_receipts", StringComparison.Ordinal);

    private static bool IsWrite(string statement) =>
        !IsReceipt(statement)
        && (statement.StartsWith("INSERT", StringComparison.Ordinal)
            || statement.StartsWith("UPDATE", StringComparison.Ordinal)
            || statement.StartsWith("DELETE", StringComparison.Ordinal));

    internal void ThrowIfFailingBeforeSave()
    {
        if (_failOperationsBeforeSave > 0)
        {
            _failOperationsBeforeSave--;
            throw new TransientTestException("Injected: the connection dropped before any write.");
        }
    }

    internal void ThrowIfFailingAfterSave()
    {
        if (_failOperationsAfterSave > 0)
        {
            _failOperationsAfterSave--;
            throw new TransientTestException("Injected: the connection dropped after a write.");
        }
    }

    internal void ThrowIfFailingCommit(DbTransaction transaction)
    {
        if (_failCommit)
        {
            _failCommit = false;
            throw Lost(transaction.Connection, "before the commit");
        }
    }

    /// <summary>A driver takes a connection it has lost for closed, and the transaction went with it.</summary>
    private static TransientTestException Lost(DbConnection? connection, string where)
    {
        connection!.Close();

        return new TransientTestException($"Injected: the connection was lost {where}.");
    }

    internal bool ShouldFailCommitAcknowledgement()
    {
        if (_failCommitAcknowledgements <= 0)
        {
            return false;
        }

        _failCommitAcknowledgements--;
        AcknowledgementFailures++;

        return true;
    }
}
