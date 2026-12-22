namespace Diaspora.Platform.Operations.Privacy;

/// <summary>
/// A real delete, for an erasure (21 Dec 2026) — and for a sweep removing what was deleted long enough
/// ago, which is how Media's sweeper finally removes the rows of deleted uploads.
/// <para>
/// <b>Why it exists.</b> <c>Remove()</c> on an <c>ISoftDeletable</c> aggregate is turned into an update by
/// the platform's soft-delete conversion, so the row stays with every word in it, and modules may not
/// <c>ExecuteDelete</c>. Until this, nothing soft-deletable on the platform could be deleted at all — a
/// member who asked for their posts to go would have had them hidden.
/// </para>
/// <para>
/// <b>What it does.</b> A tracked <c>Remove</c> that the soft-delete conversion skips, committed by the
/// caller's own save and nothing else. Owned tables go with the row through the database's cascades. It
/// does <em>not</em> call the aggregate's <c>MarkDeleted</c>: a caller whose removal must raise an event —
/// a post others are told is gone — calls the aggregate's own delete first, then purges. On an entity that
/// is not soft-deletable it is an ordinary <c>Remove</c>, so a provider can purge a mixed list.
/// </para>
/// <para>
/// <b>Modules hold this, never the context.</b> The list of files that hold the <c>DbContext</c> outside a
/// repository is exact (<c>DatabaseBoundaryArchitectureTests</c>), and the implementation is internal to
/// the persistence layer, so this interface is the only way to reach the purge.
/// </para>
/// </summary>
public interface IErasurePurge
{
    /// <summary>Stages a real delete of <paramref name="entity"/>. The caller's save commits it.</summary>
    void Purge<TEntity>(TEntity entity)
        where TEntity : class;

    /// <summary>Stages a real delete of every entity in <paramref name="entities"/>.</summary>
    void PurgeRange<TEntity>(IEnumerable<TEntity> entities)
        where TEntity : class;
}

/// <summary>
/// The erasure in progress on this scope, if any (21 Dec 2026).
/// <para>
/// <b>Why a scope knows it is erasing.</b> Every save stamps the acting member into <c>ModifiedBy</c>,
/// and during a member's own erasure that is the member — on other members' rows too: a rating
/// recomputed, stock released, an offer closed. The save path asks this instead: while it is on, the
/// stamps are written as nobody. The platform has no system actor to write instead, so nobody is the
/// honest answer.
/// </para>
/// <para>
/// <b>On for the rest of the scope, with no off switch.</b> <c>AccountErasureService</c> turns it on when
/// an erasure starts, and the save that matters most comes after the service returns: the caller's, which
/// commits whatever the providers staged and did not save themselves. A switch that went off when the
/// service returned would stamp the member onto exactly those rows. The scope is the erasure's unit of
/// work, so it ends with it.
/// </para>
/// <para>
/// <b>It also tells <see cref="IErasedMemberCheck"/> the member is erased</b> from the moment the erasure
/// starts, before the anonymised account is saved: an event handled inside the erasure's own save is
/// about somebody who is already gone.
/// </para>
/// </summary>
public interface IErasureContext
{
    /// <summary>Whether an erasure has begun on this scope.</summary>
    bool IsActive { get; }

    /// <summary>Whether this member's erasure has begun on this scope.</summary>
    bool IsErasing(Guid userId);

    /// <summary>Marks the member's erasure as begun. It stays on for the rest of the scope.</summary>
    void Begin(Guid userId);
}

/// <summary>
/// <see cref="IErasureContext"/> as the platform holds it: the members whose erasure began on this
/// scope. Scoped; it has no dependencies and nothing to configure.
/// </summary>
public sealed class ErasureContext : IErasureContext
{
    private readonly HashSet<Guid> _members = [];

    public bool IsActive => _members.Count > 0;

    public bool IsErasing(Guid userId) => _members.Contains(userId);

    public void Begin(Guid userId)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("An erasure is always of somebody.", nameof(userId));
        }

        _members.Add(userId);
    }
}

/// <summary>
/// Whether a member's account has been erased — asked before anything new is written about them
/// (21 Dec 2026).
/// <para>
/// <b>The defect it closes.</b> Events raised during or after an erasure reach their consumers after it
/// has finished, and several of those consumers write fresh rows for the member they name: a
/// notification, a recommendation signal, reputation, a creator profile opened for "a member who did
/// something", an inbox counted back into existence. Each module's erasure had already run, so each of
/// those rows would be held about somebody the platform no longer holds anything about — for ever,
/// because nothing erases a member twice.
/// </para>
/// <para>
/// <b>Answered by Identity</b>, whose account is the one record that says so, and <b>remembered for the
/// scope</b>: a consumer settling a batch asks about the same member again and again. A member whose
/// erasure has begun on this scope (<see cref="IErasureContext"/>) is erased already, saved or not.
/// </para>
/// <para>
/// <b>And a member whose deletion is due is erased to every other scope (22 Dec 2026).</b> An erasure
/// saves module by module and anonymises the account last, while the events of the earlier saves are
/// already being delivered elsewhere. The due date is what those deliveries can see.
/// </para>
/// </summary>
public interface IErasedMemberCheck
{
    /// <summary>
    /// True when the account behind <paramref name="userId"/> has been erased, is being erased on this
    /// scope, or has a deletion that is due, which is every account an erasure may be running for
    /// elsewhere. False for a member who exists, for one waiting to be deleted — the date still ahead, so
    /// they can sign in and take it back — and for an identifier that names nobody.
    /// </summary>
    Task<bool> IsErasedAsync(Guid userId, CancellationToken cancellationToken = default);
}
