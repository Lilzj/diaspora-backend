using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Diaspora.Persistence.ChangeTracking;

/// <summary>
/// One phase of a module's erasure: stage, then save — and if either fails, let go of exactly what the
/// phase did (21 Dec 2026).
/// <para>
/// <b>Why it exists.</b> The third rule on <c>IDataErasureProvider</c>: <c>AccountErasureService</c>
/// catches a provider's exception and carries on, and the caller then saves the shared context. Whatever
/// a failed provider left staged would be written by that save — or, worse, would fail it again and take
/// every later provider's save and the caller's security event down with it. So a phase that fails
/// detaches what it added, changed, removed or read, and nothing else.
/// </para>
/// <para>
/// <b>What an earlier round of the same save had accepted goes too (22 Dec 2026).</b> A save here is a
/// loop inside one transaction: the phase's rows, then the events they raised, then whatever the handlers
/// changed. When that last write loses a race the transaction rolls back, but EF has already accepted the
/// first round, so the phase's rows stand in the tracker as <c>Unchanged</c> with values the database
/// never kept. Letting go only of what was still staged left them there; a second attempt would have read
/// them, found an event already cancelled and a contact already cleared, and reported an erasure that
/// never happened. <c>AccountErasureService</c> does ask again after a lost race, so everything whose
/// state moved during the phase is let go, whichever round moved it.
/// </para>
/// <para>
/// <b>A whole aggregate at a time.</b> An owned row let go while its owner stayed would leave the owner
/// holding the old copy beside the one the next read brings. Aggregates refer to each other by identifier
/// on this platform, never by navigation, so what an entry's navigations reach is its own aggregate.
/// </para>
/// <para>
/// <b>Never what was somebody else's.</b> The entries already pending when the phase began — the
/// caller's, an earlier provider's — are left as they were, so a failure here costs nobody else their
/// work; and so is anything tracked before the phase that the phase did not touch, such as the account the
/// sweep is holding, which Identity anonymises in place. Never <c>ChangeTracker.Clear()</c>: it would drop
/// both. What the phase did outside the database (a token revoked, a file deleted) is not undone, and does
/// not need to be: the rules require it to be safe to repeat, and a re-run repeats it.
/// </para>
/// </summary>
public static class ErasureStaging
{
    /// <summary>
    /// Runs <paramref name="stage"/>, then saves. On any failure, everything the phase staged, changed or
    /// read is detached and the exception goes on to the caller, so asking again starts from what the
    /// database holds.
    /// </summary>
    public static async Task SaveStagedAsync(
        this DiasporaDbContext context, Func<Task> stage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(stage);

        using var phase = new Phase(context);

        try
        {
            await stage();
            await context.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            phase.LetGo();
            throw;
        }
    }

    /// <summary>What the tracker held when a phase began, and what has moved in it since.</summary>
    private sealed class Phase : IDisposable
    {
        private readonly DiasporaDbContext _context;

        /// <summary>Everything tracked when the phase began, by instance.</summary>
        private readonly HashSet<object> _tracked = new(ReferenceEqualityComparer.Instance);

        /// <summary>The part of it that was already waiting for a save: somebody else's work.</summary>
        private readonly HashSet<object> _pending = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Everything whose state has moved since, saved or not. Heard rather than worked out at the end,
        /// because an accepted row looks like one nobody touched.
        /// </summary>
        private readonly HashSet<object> _moved = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Which entities belong together, both ways. Noted when the phase begins as well as when it
        /// fails: a row removed from its owner in between is reachable only as it was.
        /// </summary>
        private readonly Dictionary<object, List<object>> _links = new(ReferenceEqualityComparer.Instance);

        public Phase(DiasporaDbContext context)
        {
            _context = context;

            // Detects the caller's unsaved changes first, so they are known to be the caller's.
            foreach (var entry in _context.ChangeTracker.Entries())
            {
                _tracked.Add(entry.Entity);

                if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                {
                    _pending.Add(entry.Entity);
                }

                Link(entry);
            }

            _context.ChangeTracker.StateChanged += Moved;
        }

        /// <summary>
        /// Detaches every aggregate the phase moved or brought in, except what was pending before it.
        /// Materialised first: changing an entry's state reshapes the tracker's own collections.
        /// </summary>
        public void LetGo()
        {
            // Detects what the phase changed and never saved, which the event then reports.
            var entries = _context.ChangeTracker.Entries().ToList();
            entries.ForEach(Link);

            var going = new HashSet<object>(ReferenceEqualityComparer.Instance);
            var reached = new Queue<object>(_moved.Concat(
                entries.Select(entry => entry.Entity).Where(entity => !_tracked.Contains(entity))));

            while (reached.TryDequeue(out var entity))
            {
                if (_pending.Contains(entity) || !going.Add(entity))
                {
                    continue;
                }

                foreach (var linked in _links.GetValueOrDefault(entity) ?? [])
                {
                    reached.Enqueue(linked);
                }
            }

            foreach (var entry in entries.Where(entry => going.Contains(entry.Entity)))
            {
                entry.State = EntityState.Detached;
            }
        }

        public void Dispose() => _context.ChangeTracker.StateChanged -= Moved;

        private void Moved(object? sender, EntityStateChangedEventArgs moved) => _moved.Add(moved.Entry.Entity);

        private void Link(EntityEntry entry)
        {
            foreach (var navigation in entry.Navigations)
            {
                switch (navigation)
                {
                    case ReferenceEntry { CurrentValue: { } target }:
                        Link(entry.Entity, target);
                        break;

                    case CollectionEntry { CurrentValue: { } targets }:
                        foreach (var item in targets)
                        {
                            Link(entry.Entity, item);
                        }

                        break;
                }
            }
        }

        private void Link(object one, object other)
        {
            Of(one).Add(other);
            Of(other).Add(one);

            List<object> Of(object entity)
            {
                if (!_links.TryGetValue(entity, out var linked))
                {
                    _links[entity] = linked = [];
                }

                return linked;
            }
        }
    }
}
