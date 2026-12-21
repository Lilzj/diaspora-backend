using Microsoft.EntityFrameworkCore;

namespace Diaspora.Persistence.ChangeTracking;

/// <summary>
/// One phase of a module's erasure: stage, then save — and if either fails, let go of exactly what the
/// phase staged (21 Dec 2026).
/// <para>
/// <b>Why it exists.</b> The third rule on <c>IDataErasureProvider</c>: <c>AccountErasureService</c>
/// catches a provider's exception and carries on, and the caller then saves the shared context. Whatever
/// a failed provider left staged would be written by that save — or, worse, would fail it again and take
/// every later provider's save and the caller's security event down with it. So a phase that fails
/// detaches what it added, changed or removed, and nothing else.
/// </para>
/// <para>
/// <b>Only what this phase staged.</b> The entries already pending when the phase began — the caller's,
/// an earlier provider's — are left as they were, so a failure here costs nobody else their work. Never
/// <c>ChangeTracker.Clear()</c>: it would drop the caller's security event with everything else. What
/// the phase did outside the database (a token revoked, a file deleted) is not undone, and does not need
/// to be: the rules require it to be safe to repeat, and a re-run repeats it.
/// </para>
/// </summary>
public static class ErasureStaging
{
    /// <summary>
    /// Runs <paramref name="stage"/>, then saves. On any failure, every entry the phase staged is
    /// detached and the exception goes on to the caller.
    /// </summary>
    public static async Task SaveStagedAsync(
        this DiasporaDbContext context, Func<Task> stage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(stage);

        var pending = Pending(context);

        try
        {
            await stage();
            await context.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            Release(context, pending);
            throw;
        }
    }

    /// <summary>The entries already waiting for a save, by instance.</summary>
    private static HashSet<object> Pending(DiasporaDbContext context) =>
        context.ChangeTracker.Entries()
            .Where(entry => IsStaged(entry.State))
            .Select(entry => entry.Entity)
            .ToHashSet(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Detaches every staged entry that was not pending before the phase. Materialised first: changing
    /// an entry's state reshapes the tracker's own collections.
    /// </summary>
    private static void Release(DiasporaDbContext context, HashSet<object> pending)
    {
        var staged = context.ChangeTracker.Entries()
            .Where(entry => IsStaged(entry.State) && !pending.Contains(entry.Entity))
            .ToList();

        foreach (var entry in staged)
        {
            entry.State = EntityState.Detached;
        }
    }

    private static bool IsStaged(EntityState state) =>
        state is EntityState.Added or EntityState.Modified or EntityState.Deleted;
}
