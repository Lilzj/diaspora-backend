using Diaspora.Platform.Operations.Privacy;

namespace Diaspora.Persistence.ChangeTracking;

/// <summary>
/// <see cref="IErasurePurge"/> on the request's own context (21 Dec 2026).
/// <para>
/// <b>Internal, and that is the boundary.</b> A module that could name this type, or reach the staging
/// member on <see cref="DiasporaDbContext"/>, could delete for real outside an erasure and around the
/// rule that a module's deletes are soft. It holds the interface; the container hands it this.
/// </para>
/// <para>
/// Nothing is written here. The purge is a tracked <c>Remove</c> recorded on the context, and the
/// caller's save is the only thing that commits it — the same unit of work as everything else the
/// provider changed, so a provider that throws before its save leaves nothing deleted.
/// </para>
/// </summary>
internal sealed class ErasurePurge : IErasurePurge
{
    private readonly DiasporaDbContext _context;

    public ErasurePurge(DiasporaDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    public void Purge<TEntity>(TEntity entity)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);

        _context.StagePurge(entity);
    }

    public void PurgeRange<TEntity>(IEnumerable<TEntity> entities)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entities);

        foreach (var entity in entities)
        {
            Purge(entity);
        }
    }
}
