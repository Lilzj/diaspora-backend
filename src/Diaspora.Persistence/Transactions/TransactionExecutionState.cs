using Diaspora.Platform.Transactions;

namespace Diaspora.Persistence.Transactions;

/// <summary>
/// What one transactional execution carries across the execution strategy's attempts.
/// <para>
/// The execution strategy hands this back to both the operation and the verification delegate, so
/// it is the only place the two can agree on anything. Three of its fields are load-bearing:
/// </para>
/// <list type="bullet">
/// <item>
/// <see cref="ReceiptId"/> is new for every attempt, and verification asks about the last one: "did
/// <em>this</em> transaction commit". An attempt that reached its commit is not followed by another
/// that writes, so there is no earlier one to ask about.
/// </item>
/// <item>
/// <see cref="Result"/> is captured before the commit is attempted. If the commit turns out to
/// have landed after all, the strategy returns this rather than replaying — the caller gets the
/// result of work that really did happen.
/// </item>
/// <item>
/// <see cref="CommitAttempted"/> distinguishes a failure during the operation, where nothing can have
/// been committed and verification would be a wasted round trip, from a failure at the commit, where it
/// is the only thing that can answer the question.
/// </item>
/// </list>
/// <para>
/// A class rather than a struct: the strategy passes it by value to each delegate, and the state
/// each attempt records has to be visible to the next one.
/// </para>
/// </summary>
internal sealed class TransactionExecutionState<TResult>
{
    public TransactionExecutionState(Func<CancellationToken, Task<TResult>> operation, bool startsOnce)
    {
        Operation = operation;
        StartsOnce = startsOnce;
        ReceiptId = string.Empty;
    }

    public Func<CancellationToken, Task<TResult>> Operation { get; }

    /// <summary>
    /// Whether the operation is somebody's work, which is not begun a second time, or only the save of what
    /// the change tracker holds.
    /// </summary>
    public bool StartsOnce { get; }

    /// <summary>The receipt of the attempt that is under way, or was the last.</summary>
    public string ReceiptId { get; set; }

    /// <summary>How many times the strategy has entered the operation.</summary>
    public int Attempts { get; set; }

    /// <summary>Set once the commit has been reached, cleared when a fresh attempt begins.</summary>
    public bool CommitAttempted { get; set; }

    /// <summary>The operation's result, captured before the commit was attempted.</summary>
    public TResult? Result { get; set; }

    /// <summary>
    /// The failure that ended the last attempt. Carried so that when the platform refuses to
    /// replay, the exception it raises names the real cause rather than only its own verdict.
    /// </summary>
    public Exception? LastFailure { get; set; }
}
