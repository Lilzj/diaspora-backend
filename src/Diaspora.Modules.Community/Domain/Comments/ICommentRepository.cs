using Diaspora.Contracts.Community.V1;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Pagination;

namespace Diaspora.Modules.Community.Domain.Comments;

/// <summary>Reads and writes comments, on any kind of content.</summary>
public interface ICommentRepository
{
    Task<Comment?> GetAsync(CommentId id, CancellationToken cancellationToken = default);

    /// <summary>One comment, untracked: what is asked once for every picture in a thread.</summary>
    Task<Comment?> GetUntrackedAsync(CommentId id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a thread has a place for this comment. Not once staff took it down, or one that it is beneath
    /// (24 Dec 2026): it is out of the thread until they put that back.
    /// </summary>
    Task<bool> IsInThreadAsync(CommentId id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Top-level comments on a piece of content, newest-or-pinned first, cursor-paged.
    /// <para>
    /// Top-level only, deliberately. A thread is fetched a page of roots at a time and replies
    /// are fetched per root, because a single flat page of a thousand comments returns the
    /// deepest corner of one argument and none of the other nine conversations.
    /// </para>
    /// </summary>
    Task<CursorPagedResult<Comment>> ListRootsAsync(
        ContentReference content,
        FeedCursor? cursor,
        int limit,
        bool includeHidden,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Every descendant of a comment, by prefix scan on the materialised path. The reason the
    /// path column exists.
    /// </summary>
    Task<IReadOnlyList<Comment>> ListSubtreeAsync(
        Comment root, int maxDepth, CancellationToken cancellationToken = default);

    /// <summary>
    /// Everything beneath these top-level comments of one piece of content, at every level (24 Dec 2026), for all of
    /// them at once.
    /// <para>
    /// No more than <paramref name="maxPerRoot"/> for each. The nearest level comes first, and in a level what is pinned
    /// and then the oldest, so what a limit leaves out is the far end of a conversation. It never keeps an answer to a
    /// comment it leaves out: <see cref="CommentThread"/> would show that one at the top.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<Comment>> ListRepliesAsync(
        ContentReference content,
        IReadOnlyCollection<CommentId> rootIds,
        int maxPerRoot,
        bool includeHidden,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// How many replies each of these comments has that the thread leaves out: those that staff took down
    /// (24 Dec 2026), and those of members waiting for their account to be deleted (23 Dec 2026). The stored number
    /// of replies counts them, because either may come back.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, int>> CountRepliesLeftOutAsync(
        IReadOnlyCollection<CommentId> commentIds, CancellationToken cancellationToken = default);

    /// <summary>How many comments the thread has. Not those that staff took down, or what is beneath them.</summary>
    Task<int> CountAsync(
        ContentReference content, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, int>> CountManyAsync(
        IReadOnlyCollection<ContentReference> contents,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Comment>> ListByAuthorAsync(
        UserId authorId, int limit, CancellationToken cancellationToken = default);

    Task AddAsync(Comment comment, CancellationToken cancellationToken = default);

    void Remove(Comment comment);
}
