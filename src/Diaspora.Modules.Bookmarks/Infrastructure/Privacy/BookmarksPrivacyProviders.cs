using Diaspora.Modules.Bookmarks.Domain;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Bookmarks.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the one data set it holds about a member.</summary>
internal static class BookmarksPrivacy
{
    public const string Module = BookmarksModuleMetadata.Name;

    public const string BookmarksDataSet = "bookmarks";
}

/// <summary>
/// Erases the things a member saved — 21 Dec 2026.
/// <para>
/// <b>A bookmark is the member's own note to themselves, so it goes.</b> Nothing else on the platform
/// points at one, and a bookmark is not soft-deletable, so the tracked remove is a real delete.
/// </para>
/// <para>
/// <b>Other members' bookmarks of the member's content are theirs, and stay.</b> They point at a guide
/// or a listing by identifier; when the owning module removes that content, the bookmark is one a reader
/// already has to treat as "not found". The saver directory Automation asks ("who saved this guide")
/// stops returning the member the moment their rows are gone.
/// </para>
/// </summary>
public sealed class BookmarksDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;

    public BookmarksDataErasureProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        _dbContext = dbContext;
    }

    public string Module => BookmarksPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var bookmarks = await _dbContext.Set<Bookmark>().IgnoreQueryFilters()
            .CountAsync(row => row.UserId == member, cancellationToken);

        return [Deleted(bookmarks)];
    }

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var bookmarks = await _dbContext.Set<Bookmark>().IgnoreQueryFilters()
            .Where(row => row.UserId == member)
            .ToListAsync(cancellationToken);

        if (bookmarks.Count > 0)
        {
            await _dbContext.SaveStagedAsync(
                () =>
                {
                    _dbContext.Set<Bookmark>().RemoveRange(bookmarks);
                    return Task.CompletedTask;
                },
                cancellationToken);
        }

        return [Deleted(bookmarks.Count)];
    }

    private static ErasureResult Deleted(int count) =>
        new(BookmarksPrivacy.Module, BookmarksPrivacy.BookmarksDataSet,
            count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);
}

/// <summary>
/// Gives a member back what they saved — 21 Dec 2026: what kind of thing, which one, the note they
/// wrote on it, and when.
/// </summary>
public sealed class BookmarksDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public BookmarksDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        _dbContext = dbContext;
    }

    public string Module => BookmarksPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var bookmarks = await _dbContext.Set<Bookmark>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.UserId == member)
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        return
        [
            new ExportSection(
                BookmarksPrivacy.Module,
                BookmarksPrivacy.BookmarksDataSet,
                [
                    .. bookmarks.Select(bookmark => (IReadOnlyDictionary<string, object?>)
                        new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["targetType"] = bookmark.TargetType,
                            ["targetId"] = bookmark.TargetId,
                            ["note"] = bookmark.Note,
                            ["createdAt"] = bookmark.CreatedAt,
                        }),
                ]),
        ];
    }
}
