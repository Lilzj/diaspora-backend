using System.Data.Common;

namespace Diaspora.UnitTests.Persistence.Transactions;

/// <summary>
/// What PostgreSQL answers the one of two transactions that it ends because they wait for each other. SQLite has one
/// writer at a time and never says it.
/// </summary>
public sealed class DeadlockTestException : DbException
{
    /// <summary>PostgreSQL's own code. The standard has only <c>40001</c>, for any two that got in each other's way.</summary>
    public const string Deadlock = "40P01";

    public DeadlockTestException(string sqlState) : base("Injected: another transaction won.")
    {
        SqlState = sqlState;
    }

    public override string SqlState { get; }
}
