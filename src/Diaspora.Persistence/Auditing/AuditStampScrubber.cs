using System.Reflection;
using Diaspora.Domain.Abstractions;
using Diaspora.Persistence.Atomic;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Persistence.Auditing;

/// <summary>
/// Clears the authorship stamps that name a member being erased (21 Dec 2026).
/// <para>
/// <b>What it is for.</b> <c>CreatedBy</c>, <c>ModifiedBy</c> and <c>DeletedBy</c> hold the acting member's
/// identifier as text on every audited row, so a row an erasure keeps — a notice the community was told,
/// an initiative others still run — keeps naming the member in its stamps long after their name has gone
/// from it. A provider cutting the link between such a row and the member calls this for the row's type,
/// last, after its own saves. The stamps an erasure's own save would write are a different problem, and
/// <c>IErasureContext</c> already stops those.
/// </para>
/// <para>
/// <b>Moved here from CommunityProgramme</b>, which wrote the first one for its own four tables, so every
/// provider has the same one. It matches what the platform's writers actually wrote, which is two forms:
/// the debug string a derived record's <c>ToString</c> produces, <c>UserId { Value = … }</c>, from the save
/// path, and the bare identifier, from the handlers and <c>User.Anonymize</c> that stamp deletions
/// themselves. Both contain the identifier in .NET's default form, and that is what is matched. A stamp
/// naming somebody else is left alone.
/// </para>
/// </summary>
public interface IAuditStampScrubber
{
    /// <summary>
    /// How many rows of <typeparamref name="TEntity"/> carry a stamp naming the member, rows deleted
    /// earlier included. For a preview, which changes nothing.
    /// </summary>
    Task<int> CountAsync<TEntity>(Guid userId, CancellationToken cancellationToken = default)
        where TEntity : class, IAuditableEntity;

    /// <summary>
    /// Clears every stamp naming the member on the rows of <typeparamref name="TEntity"/>, and returns how
    /// many rows it changed. Zero on a second run.
    /// </summary>
    Task<int> ScrubAsync<TEntity>(Guid userId, CancellationToken cancellationToken = default)
        where TEntity : class, IAuditableEntity;
}

/// <summary>
/// <see cref="IAuditStampScrubber"/> through the platform's guarded update.
/// <para>
/// <b>Not through the change tracker, deliberately.</b> A tracked save re-stamps <c>ModifiedBy</c> — with
/// nobody while an erasure is under way, but with whoever is acting otherwise — and the point is to leave
/// no stamp behind. <see cref="IAtomicUpdateExecutor"/> writes <c>column = NULL</c> by key and nothing
/// else, inside the caller's transaction when there is one.
/// </para>
/// <para>
/// <b>A tracked copy is brought into line rather than detached.</b> The first version detached it, which
/// also threw away anything else the caller had staged on that row. Now the cleared columns are set to
/// what the row holds, current and original both, so the tracked copy can never write the old stamp back
/// and every other change on it still saves.
/// </para>
/// </summary>
public sealed class AuditStampScrubber : IAuditStampScrubber
{
    private const string CreatedBy = nameof(IAuditableEntity.CreatedBy);
    private const string ModifiedBy = nameof(IAuditableEntity.ModifiedBy);
    private const string DeletedBy = nameof(ISoftDeletable.DeletedBy);

    private readonly DiasporaDbContext _dbContext;
    private readonly IAtomicUpdateExecutor _atomic;

    public AuditStampScrubber(DiasporaDbContext dbContext, IAtomicUpdateExecutor atomic)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(atomic);

        _dbContext = dbContext;
        _atomic = atomic;
    }

    public async Task<int> CountAsync<TEntity>(Guid userId, CancellationToken cancellationToken = default)
        where TEntity : class, IAuditableEntity =>
        await Naming<TEntity>(Stamp(userId)).CountAsync(cancellationToken);

    public async Task<int> ScrubAsync<TEntity>(Guid userId, CancellationToken cancellationToken = default)
        where TEntity : class, IAuditableEntity
    {
        var stamp = Stamp(userId);
        var key = KeyOf<TEntity>();

        var rows = await Naming<TEntity>(stamp).AsNoTracking().ToListAsync(cancellationToken);

        foreach (var row in rows)
        {
            var id = key.GetValue(row)
                ?? throw new InvalidOperationException($"A {typeof(TEntity).Name} row has no key.");

            var update = AtomicUpdate.For<TEntity>(id);
            var cleared = new List<string>(3);

            if (Names(row.CreatedBy, stamp))
            {
                update.Set(entity => entity.CreatedBy, null);
                cleared.Add(CreatedBy);
            }

            if (Names(row.ModifiedBy, stamp))
            {
                update.Set(entity => entity.ModifiedBy, null);
                cleared.Add(ModifiedBy);
            }

            if (row is ISoftDeletable deletable && Names(deletable.DeletedBy, stamp))
            {
                update.Set(entity => ((ISoftDeletable)entity).DeletedBy, null);
                cleared.Add(DeletedBy);
            }

            await _atomic.ExecuteAsync(update, cancellationToken);

            BringTrackedCopyIntoLine<TEntity>(key.Name, id, cleared);
        }

        return rows.Count;
    }

    /// <summary>The identifier as every stamp holds it: .NET's default form, lower case, hyphenated.</summary>
    private static string Stamp(Guid userId) => userId.ToString();

    private static bool Names(string? value, string stamp) =>
        value?.Contains(stamp, StringComparison.Ordinal) == true;

    /// <summary>
    /// The rows any of whose stamps contains the member's identifier, deleted ones included — a row the
    /// member deleted still carries their name in <c>DeletedBy</c>. By property name, because an
    /// interface member reached through a type parameter is the shape a provider-specific translator is
    /// least sure of, and <c>DeletedBy</c> exists only on soft-deletable types.
    /// </summary>
    private IQueryable<TEntity> Naming<TEntity>(string stamp)
        where TEntity : class, IAuditableEntity
    {
        var rows = _dbContext.Set<TEntity>().IgnoreQueryFilters();

        return typeof(ISoftDeletable).IsAssignableFrom(typeof(TEntity))
            ? rows.Where(row =>
                EF.Property<string?>(row, CreatedBy)!.Contains(stamp) ||
                EF.Property<string?>(row, ModifiedBy)!.Contains(stamp) ||
                EF.Property<string?>(row, DeletedBy)!.Contains(stamp))
            : rows.Where(row =>
                EF.Property<string?>(row, CreatedBy)!.Contains(stamp) ||
                EF.Property<string?>(row, ModifiedBy)!.Contains(stamp));
    }

    /// <summary>
    /// The key property, read off the model. The guarded update addresses a single-column key, which
    /// every aggregate on this platform has, and the key is read from the CLR property because it is the
    /// strongly typed identifier the update expects rather than the stored form.
    /// </summary>
    private PropertyInfo KeyOf<TEntity>()
    {
        var key = _dbContext.Model.FindEntityType(typeof(TEntity))?.FindPrimaryKey()
            ?? throw new InvalidOperationException($"'{typeof(TEntity).Name}' is not mapped with a key.");

        if (key.Properties is not [{ PropertyInfo: { } property }])
        {
            throw new InvalidOperationException(
                $"'{typeof(TEntity).Name}' has no single-column key on a property, so its stamps cannot be " +
                "addressed by statement.");
        }

        return property;
    }

    private void BringTrackedCopyIntoLine<TEntity>(string keyName, object id, List<string> cleared)
        where TEntity : class
    {
        foreach (var entry in _dbContext.ChangeTracker.Entries<TEntity>()
                     .Where(entry => Equals(entry.Property(keyName).CurrentValue, id))
                     .ToList())
        {
            foreach (var column in cleared)
            {
                var property = entry.Property(column);

                // Original first, so the current value matches it and the column is not marked changed.
                property.OriginalValue = null;
                property.CurrentValue = null;
                property.IsModified = false;
            }
        }
    }
}
