using Diaspora.Contracts.Community.V1;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Enums;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Policies;
using Diaspora.Modules.Community.Domain.ValueObjects;
using Diaspora.Persistence;
using Diaspora.Persistence.Paging;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Pagination;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Community.Persistence.Repositories;

/// <summary>EF Core repository for comments.</summary>
public sealed class CommentRepository : ICommentRepository
{
    // Comment.PathSeparator as text: added to a path inside a query, a char does not translate.
    private const string Separator = "/";

    private readonly DiasporaDbContext _dbContext;
    private readonly ILeavingMembers _leaving;

    public CommentRepository(DiasporaDbContext dbContext, ILeavingMembers leaving)
    {
        _dbContext = dbContext;
        _leaving = leaving;
    }

    private DbSet<Comment> Comments => _dbContext.Set<Comment>();

    public async Task<Comment?> GetAsync(
        CommentId id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(id);

        return await Comments
            .Include(comment => comment.Mentions)
            .FirstOrDefaultAsync(comment => comment.Id == id, cancellationToken);
    }

    public async Task<Comment?> GetUntrackedAsync(
        CommentId id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(id);

        return await Comments
            .AsNoTracking()
            .FirstOrDefaultAsync(comment => comment.Id == id, cancellationToken);
    }

    public async Task<bool> IsInThreadAsync(
        CommentId id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(id);

        return await NotTakenDown(Comments).AnyAsync(comment => comment.Id == id, cancellationToken);
    }

    public async Task<CursorPagedResult<Comment>> ListRootsAsync(
        ContentReference content,
        FeedCursor? cursor,
        int limit,
        bool includeHidden,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        var query = Comments
            .Include(comment => comment.Mentions)
            .Where(comment =>
                comment.Content.Type == content.Type &&
                comment.Content.Id == content.Id &&
                comment.ParentCommentId == null);

        if (!includeHidden)
        {
            query = query.Where(comment => comment.Status != CommentStatus.Hidden);
        }

        query = InSight(query, await _leaving.ListAsync(cancellationToken));

        if (cursor is not null)
        {
            var (start, end) = FeedBoundary.Window(cursor);
            var tie = CursorBoundary.Exclusion(cursor.BoundaryIds, CommentId.From);
            var seen = tie.Ids;
            var exhausted = tie.IsExhausted;

            // Two faults were live here. The boundary dropped every comment sharing the last
            // one's millisecond — and a burst of replies to the same post shares one readily.
            // And the ordering leads with IsPinned while the cursor compared only CreatedAt, so
            // a pinned comment, being older than the boundary, satisfied the filter and sorted
            // straight back to the top of every page. The cursor has to carry every column the
            // ORDER BY leads with. See CursorBoundary.
            query = cursor.LeadingFlag
                // Still inside the pinned block: continue through it, then everything unpinned,
                // all of which sorts after any pinned comment however old.
                ? query.Where(comment =>
                    !comment.IsPinned
                    || comment.CreatedAt < start
                    || (comment.CreatedAt >= start
                        && comment.CreatedAt < end
                        && !exhausted && !seen.Contains(comment.Id)))
                : query.Where(comment =>
                    !comment.IsPinned
                    && (comment.CreatedAt < start
                        || (comment.CreatedAt >= start
                            && comment.CreatedAt < end
                            && !exhausted && !seen.Contains(comment.Id))));
        }

        var items = await query
            .OrderByDescending(comment => comment.IsPinned)
            .ThenByDescending(comment => comment.CreatedAt)
            .ThenByDescending(comment => comment.Id)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);

        var hasMore = items.Count > limit;

        if (hasMore)
        {
            items.RemoveAt(items.Count - 1);
        }

        var next = hasMore && items.Count > 0
            ? FeedCursor.FromTimestamp(
                items[^1].CreatedAt,
                items[^1].Id.Value,
                FeedBoundary.Key(
                    items, comment => comment.CreatedAt, comment => comment.Id.Value, cursor),
                items[^1].IsPinned).Encode()
            : null;

        return CursorPagedResult<Comment>.Create(items, next, hasMore);
    }

    /// <summary>
    /// A subtree, by prefix scan on the materialised path. The reason the path column exists.
    /// </summary>
    public async Task<IReadOnlyList<Comment>> ListSubtreeAsync(
        Comment root, int maxDepth, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);

        var prefix = root.Path + Comment.PathSeparator;

        return await Comments
            .Include(comment => comment.Mentions)
            .Where(comment =>
                comment.Path.StartsWith(prefix) && comment.Depth <= root.Depth + maxDepth)
            .OrderBy(comment => comment.Path)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Comment>> ListRepliesAsync(
        ContentReference content,
        IReadOnlyCollection<CommentId> rootIds,
        int maxPerRoot,
        bool includeHidden,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(rootIds);

        if (rootIds.Count == 0)
        {
            return [];
        }

        var rootPaths = rootIds.Select(id => id.Value.ToString("N")).ToList();

        // By the content, which has an index. PostgreSQL has none for the start of a path: ix_comments_path does not
        // serve a prefix under a database's usual collation, and the whole table is read (EXPLAIN, 24 Dec 2026).
        var written = Comments.Where(comment =>
            comment.Content.Type == content.Type
            && comment.Content.Id == content.Id
            && comment.ParentCommentId != null
            && comment.Depth <= CommunityLimits.MaxCommentDepth
            && rootPaths.Contains(comment.Path.Substring(0, Comment.PathSegmentLength)));

        if (!includeHidden)
        {
            written = NotTakenDown(written);
        }

        // Which of them are shown is settled on their keys, and only those are read in full: a limit for each root
        // does not translate on every provider, and a conversation may have thousands. The nearest level comes first,
        // so that a limit never leaves out a comment and keeps an answer to it.
        var replies = await InSight(written, await _leaving.ListAsync(cancellationToken))
            .OrderBy(comment => comment.Depth)
            .ThenByDescending(comment => comment.IsPinned)
            .ThenBy(comment => comment.CreatedAt)
            .ThenBy(comment => comment.Id)
            .Select(comment => new { comment.Id, Root = comment.Path.Substring(0, Comment.PathSegmentLength) })
            .ToListAsync(cancellationToken);

        var shown = replies
            .GroupBy(reply => reply.Root)
            .SelectMany(conversation => conversation.Take(maxPerRoot))
            .Select(reply => reply.Id)
            .ToList();

        if (shown.Count == 0)
        {
            return [];
        }

        return await Comments
            .Include(comment => comment.Mentions)
            .Where(comment => shown.Contains(comment.Id))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, int>> CountRepliesLeftOutAsync(
        IReadOnlyCollection<CommentId> commentIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commentIds);

        if (commentIds.Count == 0)
        {
            return new Dictionary<Guid, int>();
        }

        var leaving = await _leaving.ListAsync(cancellationToken);

        // A deleted reply came off the stored number when it was deleted.
        var parents = await Comments
            .Where(comment => comment.ParentCommentId != null
                && commentIds.Contains(comment.ParentCommentId)
                && (comment.Status == CommentStatus.Hidden
                    || (comment.Status != CommentStatus.Deleted && leaving.Contains(comment.AuthorId))))
            .Select(comment => comment.ParentCommentId!)
            .ToListAsync(cancellationToken);

        return parents.GroupBy(parent => parent.Value).ToDictionary(group => group.Key, group => group.Count());
    }

    public async Task<int> CountAsync(
        ContentReference content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        return await InSight(NotTakenDown(Comments), await _leaving.ListAsync(cancellationToken)).CountAsync(
            comment => comment.Content.Type == content.Type && comment.Content.Id == content.Id,
            cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, int>> CountManyAsync(
        IReadOnlyCollection<ContentReference> contents,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contents);

        if (contents.Count == 0)
        {
            return new Dictionary<string, int>(StringComparer.Ordinal);
        }

        var ids = contents.Select(content => content.Id).Distinct().ToList();

        var rows = await InSight(NotTakenDown(Comments), await _leaving.ListAsync(cancellationToken))
            .Where(comment => ids.Contains(comment.Content.Id))
            .GroupBy(comment => new { comment.Content.Type, comment.Content.Id })
            .Select(group => new { group.Key.Type, group.Key.Id, Count = group.Count() })
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(
            row => ContentReference.Create(row.Type, row.Id).Key,
            row => row.Count,
            StringComparer.Ordinal);
    }

    public async Task<IReadOnlyList<Comment>> ListByAuthorAsync(
        UserId authorId, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(authorId);

        return await Comments
            .Where(comment => comment.AuthorId == authorId)
            .OrderByDescending(comment => comment.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    public async Task AddAsync(Comment comment, CancellationToken cancellationToken = default) =>
        await Comments.AddAsync(comment, cancellationToken);

    public void Remove(Comment comment) => Comments.Remove(comment);

    /// <summary>
    /// The comments that staff did not take down, and that are not beneath one they did. A path starts with the
    /// path of everything above it, and with its own.
    /// </summary>
    private IQueryable<Comment> NotTakenDown(IQueryable<Comment> query)
    {
        var takenDown = Comments.Where(comment => comment.Status == CommentStatus.Hidden);

        return query.Where(comment => !takenDown.Any(above =>
            above.Content.Type == comment.Content.Type
            && above.Content.Id == comment.Content.Id
            && comment.Path.StartsWith(above.Path)));
    }

    /// <summary>
    /// The comments a thread and its count are made of. What a member waiting for their account to be deleted
    /// wrote is left out (23 Dec 2026), unless somebody else answered beneath it: that one keeps its place, and
    /// the mapper empties it. With nobody waiting the query is returned as it came.
    /// </summary>
    private IQueryable<Comment> InSight(IQueryable<Comment> query, IReadOnlyList<UserId> leaving)
    {
        if (leaving.Count == 0)
        {
            return query;
        }

        var answers = Comments.Where(comment => !leaving.Contains(comment.AuthorId));

        return query.Where(comment =>
            !leaving.Contains(comment.AuthorId)
            || answers.Any(answer =>
                answer.Content.Type == comment.Content.Type
                && answer.Content.Id == comment.Content.Id
                && answer.Path.StartsWith(comment.Path + Separator)));
    }
}
