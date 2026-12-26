namespace Diaspora.Domain.Abstractions;

/// <summary>
/// A write failed for a transient reason that the platform could not absorb, and the transaction
/// was rolled back. Nothing of it is in the database, and the whole request can be sent again, unless
/// <see cref="MayHaveBeenSaved"/> says that this is not certain. What it had asked of somebody else by then,
/// a payment provider for example, may have been done.
/// <para>
/// <b>Why the platform declines to retry once the work has begun.</b> A rollback gives the database back
/// as it was, and not the program. What a handler added is still tracked and what it changed is still
/// changed, so doing its work again would come on top of the first time: a second row, an amount raised
/// twice. And once a <c>SaveChanges</c> has been accepted the entities are <c>Unchanged</c>, so doing it
/// again would write nothing, commit an empty transaction, and report success for work that was rolled
/// back.
/// </para>
/// <para>
/// The platform raises this instead. It is strictly better than the alternatives: replaying would write
/// twice or lose data, and either without a word. Failing here is loud and attributable.
/// </para>
/// <para>
/// Declared beside <see cref="IUnitOfWork"/> rather than in the persistence layer for the same
/// reason <see cref="ConcurrencyConflictException"/> is: the failure modes of an abstraction belong
/// with the abstraction, and nothing above the persistence boundary may reference EF Core. It maps
/// to <c>503 Service Unavailable</c>, because the honest instruction to the caller is "this did not
/// happen; try again", or "look first" where nobody knows.
/// </para>
/// <para>
/// <b>It is also what a handler gets that goes on after it lost its connection.</b> The transaction went with
/// the connection, so anything written afterwards would be committed without the rest.
/// </para>
/// </summary>
public sealed class TransientTransactionFailureException : Exception
{
    public TransientTransactionFailureException()
        : base("A transient failure rolled back the transaction. The operation did not happen.") { }

    public TransientTransactionFailureException(string message) : base(message) { }

    public TransientTransactionFailureException(string message, Exception innerException)
        : base(message, innerException) { }

    /// <summary>
    /// How many attempts the execution strategy made before the platform stopped it. None where it was the
    /// handler that was stopped, and not the strategy.
    /// </summary>
    public int Attempts { get; init; }

    /// <summary>
    /// Whether it may be in the database all the same. The connection was lost at the commit itself, and the
    /// database had not got it when it was asked, or was not there to be asked. A commit that was on its way
    /// can still arrive, so whoever sends the request again should look first.
    /// </summary>
    public bool MayHaveBeenSaved { get; init; }
}
