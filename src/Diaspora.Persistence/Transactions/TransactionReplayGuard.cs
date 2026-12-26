namespace Diaspora.Persistence.Transactions;

/// <summary>
/// Whether the work inside the current platform transaction has come so far that doing it again would
/// not be the same.
/// <para>
/// The one piece of state the replay guard needs, and the only thing the save path and the
/// transactional execution path have to agree on. Two things bring it that far:
/// </para>
/// <list type="bullet">
/// <item>
/// <b>Somebody's work has begun:</b> a command's handler, or a domain event's. A rollback takes back
/// what it did in the database, and not what it did in memory or asked of anybody else.
/// </item>
/// <item>
/// <b>A <c>SaveChanges</c> has accepted its changes.</b> The tracked entities are <c>Unchanged</c>, so
/// a second attempt would write nothing.
/// </item>
/// </list>
/// <para>
/// Set rather than inferred, because neither can be recovered from a change tracker after the fact.
/// </para>
/// <para>
/// <b>A type rather than a <c>bool</c> field because of who reads it.</b> It is written by both
/// paths, read by the retrying one, and scoped to one execution of that — a field shared between two
/// collaborators with no name for what it means is how a failure window gets reopened by somebody
/// tidying up. Named, it is obvious that clearing it in the wrong place turns data loss into a
/// reported success.
/// </para>
/// </summary>
internal sealed class TransactionReplayGuard
{
    private bool _begun;

    /// <summary>Whether a replay from here would not be the original, and must be refused instead.</summary>
    internal bool BlocksReplay => _begun;

    /// <summary>
    /// Records that somebody's work is about to run. Called before it does, because whatever it does first
    /// may already be more than a rollback takes back.
    /// </summary>
    internal void MarkHandlerStarted() => _begun = true;

    /// <summary>
    /// Records that a save inside the transaction accepted its changes. Called from the save path,
    /// which is the only place that knows it happened.
    /// </summary>
    internal void MarkWriteAccepted() => _begun = true;

    /// <summary>
    /// Clears the guard. Called once at the start of a whole execution and once when it ends,
    /// <b>never per attempt</b> — the guard's entire job is to notice what a <em>previous</em>
    /// attempt did.
    /// </summary>
    internal void Reset() => _begun = false;
}
