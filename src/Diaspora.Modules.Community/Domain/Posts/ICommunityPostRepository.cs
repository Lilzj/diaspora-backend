using Diaspora.Modules.Community.Domain.Enums;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Pagination;

namespace Diaspora.Modules.Community.Domain.Posts;

/// <summary>
/// How the module loads and stores a post it is about to change, plus the draft and expiry batches
/// whose callers act on what they loaded.
/// <para>
/// <b>Two shapes of read, and the split is load-bearing.</b> <see cref="GetAsync"/> materialises
/// the whole aggregate — attachments, hashtags, mentions, revisions, poll — because a command
/// about to mutate it needs all of it. <see cref="ICommunityPostReader"/> and
/// <see cref="ICommunityPostSearch"/> materialise a <em>lighter</em> graph, because a feed page of
/// twenty cards that eagerly loaded fifty revisions each would be four hundred extra rows nobody
/// renders.
/// </para>
/// <para>
/// Sixteen of this interface's thirty-four consumer classes call <see cref="GetAsync"/> and
/// nothing else.
/// </para>
/// </summary>
public interface ICommunityPostRepository
{
    /// <summary>The full aggregate. For commands.</summary>
    Task<CommunityPost?> GetAsync(
        CommunityPostId id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CommunityPost>> ListDraftsAsync(
        UserId authorId, int limit, CancellationToken cancellationToken = default);

    /// <summary>Published posts past their expiry. The sweeper's query.</summary>
    Task<IReadOnlyList<CommunityPost>> ListExpiredAsync(
        DateTimeOffset asOf, int batchSize, CancellationToken cancellationToken = default);

    Task AddAsync(CommunityPost post, CancellationToken cancellationToken = default);

    void Remove(CommunityPost post);
}

/// <summary>
/// A post for display: one untracked, a batch for a list, and the authors a feed needs to name.
/// The lighter graph, for the reason <see cref="ICommunityPostRepository"/> records.
/// </summary>
public interface ICommunityPostReader
{
    /// <summary>The reading graph: attachments, hashtags, mentions and poll, but no revisions.</summary>
    Task<CommunityPost?> GetForReadAsync(
        CommunityPostId id, CancellationToken cancellationToken = default);

    /// <summary>
    /// The post with its files and its poll, untracked: what is asked once for every picture on a screen.
    /// </summary>
    Task<CommunityPost?> GetUntrackedAsync(
        CommunityPostId id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CommunityPost>> GetManyAsync(
        IReadOnlyCollection<CommunityPostId> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// The authors of many posts, in one query.
    /// <para>
    /// Exists because almost every social write needs to know who wrote the thing being acted on
    /// — to notify them, to refuse a self-report, to skip a self-corroboration — and loading a
    /// whole post aggregate to read one identifier is the shape that makes commenting slow.
    /// </para>
    /// </summary>
    Task<IReadOnlyDictionary<Guid, Guid>> GetAuthorsAsync(
        IReadOnlyCollection<Guid> postIds, CancellationToken cancellationToken = default);
}

/// <summary>
/// Discovery: a page of posts and the counts beside it — by area, by country, corroborated, and
/// per author.
/// <para>
/// The feed query deliberately takes a <see cref="PostQueryFilter"/> rather than an
/// <c>IQueryable</c>. Handing an <c>IQueryable</c> to a feed provider would let a contributed
/// provider compose an untranslatable expression and fail at run time in another module's code —
/// which is exactly the failure mode B4 recorded when a value-converted member reached a
/// <c>StartsWith</c>.
/// </para>
/// </summary>
public interface ICommunityPostSearch
{
    /// <summary>The one query every feed provider runs, with a different filter each time.</summary>
    Task<CursorPagedResult<CommunityPost>> QueryAsync(
        PostQueryFilter filter, CancellationToken cancellationToken = default);

    Task<int> CountInAreaAsync(
        string hierarchyPathPrefix, CancellationToken cancellationToken = default);

    Task<int> CountInCountryAsync(
        string countryCode, CancellationToken cancellationToken = default);

    /// <summary>
    /// Public posts in <paramref name="categories"/> that the community has corroborated, published
    /// since <paramref name="since"/> and filed at <paramref name="hierarchyPath"/> or beneath it,
    /// counted per category.
    /// <para>
    /// Withdrawn posts are not counted — their author said the report was wrong — and neither is
    /// anything moderated away. Expired and cancelled posts are: the thing they reported happened.
    /// </para>
    /// </summary>
    Task<IReadOnlyDictionary<PostCategory, int>> CountCorroboratedAsync(
        string hierarchyPath,
        IReadOnlyCollection<PostCategory> categories,
        DateTimeOffset since,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Posts these authors first published in <c>[from, until)</c>, and how many of the authors wrote
    /// one — 21 Oct 2026, for a community's statistics. Drafts and anything hidden, removed or
    /// deleted are not counted; expired, archived, withdrawn and cancelled posts were published, so
    /// they are.
    /// </summary>
    Task<(int PostCount, int AuthorCount)> CountPublishedByAuthorsAsync(
        IReadOnlyCollection<Guid> authorIds,
        DateTimeOffset from,
        DateTimeOffset until,
        CancellationToken cancellationToken = default);
}
