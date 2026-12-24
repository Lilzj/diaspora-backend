using Diaspora.Contracts.Community.V1;
using Diaspora.Contracts.Media.V1;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Modules.Community.Domain.Bookmarks;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Enums;
using Diaspora.Modules.Community.Domain.Events;
using Diaspora.Modules.Community.Domain.Feeds;
using Diaspora.Modules.Community.Domain.Follows;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Members;
using Diaspora.Modules.Community.Domain.Mentions;
using Diaspora.Modules.Community.Domain.Moderation;
using Diaspora.Modules.Community.Domain.Polls;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Community.Domain.Reactions;
using Diaspora.Modules.Community.Domain.Shares;
using Diaspora.Modules.Community.Domain.Visibility;
using Diaspora.Modules.Media.Integration;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Community.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class CommunityPrivacy
{
    public const string Module = CommunityModuleMetadata.Name;

    public const string PostsDataSet = "posts";
    public const string OrganisationPostsDataSet = "posts published for an organisation, business or community";
    public const string PostsUnderReviewDataSet = "posts under review";
    public const string CommentsDataSet = "comments";
    public const string RepliedCommentsDataSet = "comments others replied to";
    public const string CommentsUnderReviewDataSet = "comments under review";
    public const string ReactionsDataSet = "reactions";
    public const string AlertReactionsDataSet = "reactions confirming or disputing an alert";
    public const string SharesDataSet = "shares";
    public const string MentionsMadeDataSet = "mentions you made";
    public const string BookmarksDataSet = "bookmarks";
    public const string BookmarkFoldersDataSet = "bookmark folders";
    public const string FollowsDataSet = "follows";
    public const string FeedSubscriptionsDataSet = "feed subscriptions";
    public const string AudienceRulesDataSet = "audience rules";
    public const string AudienceRulesInUseDataSet = "audience rules that posts which stay still use";
    public const string PollVotesDataSet = "poll votes";
    public const string ReportsFiledDataSet = "reports you filed";
    public const string ProfileDataSet = "your community profile";
    public const string MentionsOfYouDataSet = "mentions of you in other members' posts and comments";
    public const string ModerationDataSet = "moderation of your content";

    public const string PostRevisionsDataSet = "post revisions";
    public const string AutomatedReviewsDataSet = "automated reviews of your content";
    public const string ModeratorNotesDataSet = "moderators' notes on reports";
    public const string ReportsAboutYouDataSet = "reports about your content";

    /// <summary>The owner's words for content Q13 holds (21 Dec 2026).</summary>
    public const string UnderReviewReason = "Under review; deleted when the review ends.";

    public const string OrganisationPostsReason =
        "Published for an organisation, business or community, so they stay with it; they show you as a deleted member.";

    public const string AlertReactionsReason =
        "Kept so that what the community confirmed or disputed still stands; they show you as a deleted member.";

    public const string PollVotesReason =
        "Kept so that the results do not change; they show you as a deleted member.";

    public const string ReportsFiledReason =
        "Kept for the safety team, word for word; they show you as a deleted member.";

    public const string AudienceRulesInUseReason =
        "Posts that stay are shown to the audience these rules describe; deleting them would hide those posts from everybody.";

    public const string AutomatedReviewsReason =
        "Automated checks for abuse and fraud are signals for the safety team, not something you contributed.";

    public const string ModeratorNotesReason =
        "Moderators' notes, who resolved a report and why, are the safety team's private record.";

    public const string ReportsAboutYouReason =
        "Who reported your content, and how often, is not shared, so that reporting stays safe.";
}

/// <summary>
/// Erases what a member published and did in Community — 21 Dec 2026, PR 4a.
/// <para>
/// <b>Their own posts go for good</b> — drafts, published, expired and the ones they already deleted,
/// which still hold every word. Each not yet deleted is marked deleted first, which raises the removal
/// event Trust and the live map react to, then purged (<see cref="IErasurePurge"/>), its attachments,
/// hashtags, mentions, revisions and poll going with it by cascade. Three kinds stay: a post published
/// for an organisation, business or community stays with it under the member's identifier (Q4); a
/// post hidden pending review is held until the review ends (Q13, the module's own moderation state);
/// a post moderators removed is purged like any other. <b>The thread goes with the post</b> (Q5):
/// everybody's comments on it, and the reactions, bookmarks, shares, poll votes and mention records
/// hanging off it and its comments, without an event of their own — nobody deleted them. Reports about
/// it stay; they are the safety team's.
/// </para>
/// <para>
/// <b>A comment goes when nothing is beneath it</b> — no reply, a tombstone included, since replies
/// have no foreign key to their parent — and becomes a <see cref="Comment.EraseForAuthor"/>
/// placeholder otherwise. Both settle the counters <c>DeleteCommentCommandHandler</c> settles, once: a
/// comment the member had already deleted settled them then. Decided deepest first, so a member's
/// comment with only their own replies beneath it goes with them. A comment hidden pending review is
/// held (Q13).
/// </para>
/// <para>
/// <b>Reactions go</b>, settling the summary and the target's counters as
/// <c>ReactionService.WithdrawAsync</c> does — except one confirming or disputing a post, which stays
/// (Q7): taking it back could flip whether an alert reads as verified. <b>Shares, mentions they made,
/// bookmarks and folders, follows and feed subscriptions go</b>, the post counters settled and the
/// bookmark and follow removals announced. <b>Their audience rules go</b>, except one a post that
/// stays still uses (Q6): a deleted rule makes its posts private.
/// </para>
/// <para>
/// <b>Kept under the member's identifier</b> (rule 6), which now resolves as "Deleted member": poll
/// votes, so results do not move; reports they filed, word for word (Q12). The decisions on their
/// content and the reports about it are retained for complaints. <b>Only the decisions they were told of
/// are counted</b> (23 Dec 2026, <see cref="ModerationDecision.ToldToTheAuthor"/>): a number that rose with
/// every report would tell a member how often they were reported. That there may be more is said once for
/// the whole platform, by Trust, in a line that reads the same for everybody. The cached
/// name becomes "Deleted member" and the country goes; the row stays, because reports about the member
/// resolve through it. Mentions of them in other members' posts and comments become the plain text
/// that was typed (<c>ForgetMentionOf</c>, Q6). Follows of them, shares sent to them and the mention
/// records other members made stay: they are the other members' (Q6).
/// </para>
/// <para>
/// <b>Stored files first.</b> The attachments of every purged post and deleted or emptied comment are
/// erased through <see cref="IMediaAttachments.EraseForOwnerAsync"/> before the save, by owner — never
/// by an identifier a client supplied. A poll's option images are left: nothing ever claims them, so
/// Media's own sweep removes them two days after upload, and an identifier written into a poll could
/// name somebody else's file.
/// </para>
/// <para>
/// One phase: nothing staged here needs an event to go out while a row still exists, and every
/// counter moves on a tracked row. A data set kept unchanged reports the same on every run.
/// </para>
/// <para>
/// <b>When the time is up (23 Dec 2026).</b> A hidden post or comment that staff are done with
/// (<see cref="IErasureReviews"/>) is one like any other from then on, and goes as the others went. When nobody
/// can complain any more, the decisions about what the member published go, and so do the reports: also those they
/// were never told of, because the one line that every member reads promises it of all of them.
/// </para>
/// </summary>
public sealed class CommunityDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IErasurePurge _purge;
    private readonly IMediaAttachments _media;
    private readonly IErasureRetention _retention;
    private readonly IErasureContext _erasure;
    private readonly IErasureReviews _reviews;
    private readonly IClock _clock;

    public CommunityDataErasureProvider(
        DiasporaDbContext dbContext,
        IErasurePurge purge,
        IMediaAttachments media,
        IErasureRetention retention,
        IErasureContext erasure,
        IErasureReviews reviews,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(purge);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(retention);
        ArgumentNullException.ThrowIfNull(erasure);
        ArgumentNullException.ThrowIfNull(reviews);
        ArgumentNullException.ThrowIfNull(clock);

        _dbContext = dbContext;
        _purge = purge;
        _media = media;
        _retention = retention;
        _erasure = erasure;
        _reviews = reviews;
        _clock = clock;
    }

    public string Module => CommunityPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Results(await PlanAsync(userId, tracking: false, cancellationToken));

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        // Everything read and decided first, tracked; the very plan the preview counts.
        var plan = await PlanAsync(userId, tracking: true, cancellationToken);

        if (plan.HasWork)
        {
            await CarryOutAsync(userId, plan, cancellationToken);
        }

        return Results(plan);
    }

    /// <summary>The one phase: files, then every change staged, then one save.</summary>
    private async Task CarryOutAsync(Guid userId, Plan plan, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        await _dbContext.SaveStagedAsync(
            async () =>
            {
                // Outside effects first: the stored files of everything that goes or is emptied.
                foreach (var post in plan.PurgedPosts)
                {
                    await _media.EraseForOwnerAsync(MediaOwnerType.CommunityUpdate, post.Id.Value, cancellationToken);
                }

                foreach (var comment in plan.CommentsGoing.Concat(plan.Placeholders)
                             .Where(comment => comment.AttachmentMediaId is not null))
                {
                    await _media.EraseForOwnerAsync(MediaOwnerType.Comment, comment.Id.Value, cancellationToken);
                }

                await SettleCommentsAsync(userId, plan, now, cancellationToken);
                await SettleReactionsAsync(plan, cancellationToken);
                await SettleSharesAndBookmarksAsync(plan, cancellationToken);

                foreach (var follow in plan.Follows)
                {
                    follow.RaiseRemoved();
                }

                _dbContext.Set<Follow>().RemoveRange(plan.Follows);
                _dbContext.Set<FeedSubscription>().RemoveRange(plan.FeedSubscriptions);
                _dbContext.Set<BookmarkFolder>().RemoveRange(plan.Folders);
                _dbContext.Set<VisibilityRule>().RemoveRange(plan.RulesDeleted);
                _dbContext.Set<Mention>().RemoveRange(plan.MentionRecordsGoing);
                _dbContext.Set<PollVote>().RemoveRange(plan.PollVotesGoing);
                _dbContext.Set<ModerationDecision>().RemoveRange(plan.DecisionsGoing);
                _dbContext.Set<ContentReport>().RemoveRange(plan.ReportsGoing);

                plan.Profile?.Refresh(MemberProfile.ErasedDisplayName, countryCode: null);

                foreach (var post in plan.PostsMentioning)
                {
                    post.ForgetMentionOf(userId);
                }

                foreach (var comment in plan.CommentsMentioning)
                {
                    comment.ForgetMentionOf(userId);
                }

                // The removal event first, so Trust and the live map hear of each post as they do
                // of an author's delete; then the real delete, owned rows by cascade.
                foreach (var post in plan.PurgedPosts.Where(post => !post.IsDeleted))
                {
                    post.MarkDeleted(now, userId: null);
                }

                _purge.PurgeRange(plan.PurgedPosts);
            },
            cancellationToken);
    }

    /// <summary>
    /// Comments: the member's are removed or emptied with the counters an author's delete settles;
    /// everybody's on a purged post go with it, silently.
    /// </summary>
    private async Task SettleCommentsAsync(
        Guid userId, Plan plan, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var going = plan.CommentsGoing.Select(comment => comment.Id).ToHashSet();
        var purgedPosts = plan.PurgedPostIds;
        var member = UserId.From(userId);

        // The member's own comments that count today — not already deleted by them — take one off
        // their parent's replies and their post's comments, where those stay.
        var counted = plan.CommentsGoing
            .Where(comment => comment.AuthorId == member && comment.Status != CommentStatus.Deleted)
            .Concat(plan.Placeholders.Where(comment => comment.Status != CommentStatus.Deleted))
            .ToList();

        var parentIds = counted
            .Where(comment => comment.ParentCommentId is { } parent && !going.Contains(parent))
            .Select(comment => comment.ParentCommentId!)
            .Distinct()
            .ToList();

        var parents = parentIds.Count == 0
            ? []
            : await _dbContext.Set<Comment>()
                .Where(comment => parentIds.Contains(comment.Id))
                .ToDictionaryAsync(comment => comment.Id, cancellationToken);

        var posts = await TrackedPostsAsync(
            counted
                .Where(comment => comment.Content.Type == CommunityContentType.Post
                                  && !purgedPosts.Contains(comment.Content.Id))
                .Select(comment => comment.Content.Id),
            cancellationToken);

        foreach (var comment in counted)
        {
            if (comment.ParentCommentId is { } parentId && parents.TryGetValue(parentId, out var parent))
            {
                parent.AdjustReplies(-1);
            }

            if (comment.Content.Type == CommunityContentType.Post
                && posts.TryGetValue(comment.Content.Id, out var post))
            {
                post.ApplyEngagement(counters => counters.WithComments(-1));
            }
        }

        // An author's delete raises the removal Trust reacts to; the member's comments raise it here
        // the same way, once. Other members' comments on a purged post went with the post.
        foreach (var comment in plan.CommentsGoing.Where(comment =>
                     comment.AuthorId == member && comment.Status != CommentStatus.Deleted))
        {
            comment.MarkDeleted(now, deletedBy: null);
        }

        foreach (var placeholder in plan.Placeholders)
        {
            placeholder.EraseForAuthor(now);
        }

        _dbContext.Set<Comment>().RemoveRange(plan.CommentsGoing);
    }

    /// <summary>
    /// Reactions: the member's go with the summary and target counters
    /// <c>ReactionService.WithdrawAsync</c> settles; everybody's on what goes go with it, and so do
    /// the summaries of what goes.
    /// </summary>
    private async Task SettleReactionsAsync(Plan plan, CancellationToken cancellationToken)
    {
        var withdrawn = plan.ReactionsWithdrawn;

        if (withdrawn.Count > 0)
        {
            var definitions = await _dbContext.Set<ReactionDefinition>()
                .ToDictionaryAsync(definition => definition.Key, StringComparer.Ordinal, cancellationToken);

            var keys = withdrawn.Select(reaction => reaction.Content.Key).Distinct().ToList();

            var summaries = await _dbContext.Set<ReactionSummary>()
                .Where(summary => keys.Contains(summary.ContentKey))
                .ToDictionaryAsync(summary => summary.ContentKey, StringComparer.Ordinal, cancellationToken);

            var posts = await TrackedPostsAsync(
                withdrawn
                    .Where(reaction => reaction.Content.Type == CommunityContentType.Post)
                    .Select(reaction => reaction.Content.Id),
                cancellationToken);

            var commentIds = withdrawn
                .Where(reaction => reaction.Content.Type == CommunityContentType.Comment)
                .Select(reaction => CommentId.From(reaction.Content.Id))
                .Distinct()
                .ToList();

            var comments = commentIds.Count == 0
                ? []
                : await _dbContext.Set<Comment>()
                    .Where(comment => commentIds.Contains(comment.Id))
                    .ToDictionaryAsync(comment => comment.Id.Value, cancellationToken);

            foreach (var reaction in withdrawn)
            {
                var weight = definitions.TryGetValue(reaction.ReactionKey, out var definition)
                    ? definition.Weight
                    : 0d;

                if (summaries.TryGetValue(reaction.Content.Key, out var summary))
                {
                    summary.Adjust(reaction.ReactionKey, reaction.Sentiment, weight, -1);
                }

                if (reaction.Content.Type == CommunityContentType.Post
                    && posts.TryGetValue(reaction.Content.Id, out var post))
                {
                    post.ApplyEngagement(counters => counters.WithReactions(-1));

                    // Kept reactions are the corroborating and disputing ones; anything else on a
                    // post moves no verification count. The branch stays for a definition retuned
                    // since the reaction was given.
                    if (reaction.Sentiment == ReactionSentiment.Corroborating)
                    {
                        post.RecordCorroboration(reaction.ByVerifiedResident, -1);
                    }
                    else if (reaction.Sentiment == ReactionSentiment.Disputing)
                    {
                        post.RecordDispute(-1);
                    }
                }
                else if (reaction.Content.Type == CommunityContentType.Comment
                         && comments.TryGetValue(reaction.Content.Id, out var comment))
                {
                    comment.AdjustReactions(-1, string.Equals(reaction.ReactionKey, "like", StringComparison.Ordinal));
                }

                reaction.AddDomainEvent(new ReactionRemovedDomainEvent
                {
                    Content = reaction.Content,
                    UserId = reaction.UserId,
                    ReactionKey = reaction.ReactionKey
                });
            }
        }

        _dbContext.Set<Reaction>().RemoveRange(withdrawn);
        _dbContext.Set<Reaction>().RemoveRange(plan.ReactionsOnGoingContent);
        _dbContext.Set<ReactionSummary>().RemoveRange(plan.SummariesOfGoingContent);
    }

    /// <summary>
    /// Shares and bookmarks: the member's go and their post's counters with them, each bookmark's
    /// removal announced; everybody's on what goes go with it, a bookmark leaving its folder's count.
    /// </summary>
    private async Task SettleSharesAndBookmarksAsync(Plan plan, CancellationToken cancellationToken)
    {
        var purgedPosts = plan.PurgedPostIds;

        var posts = await TrackedPostsAsync(
            plan.Shares.Select(share => share.Content)
                .Concat(plan.Bookmarks.Select(bookmark => bookmark.Content))
                .Where(content => content.Type == CommunityContentType.Post && !purgedPosts.Contains(content.Id))
                .Select(content => content.Id),
            cancellationToken);

        foreach (var share in plan.Shares)
        {
            if (share.Content.Type == CommunityContentType.Post && posts.TryGetValue(share.Content.Id, out var post))
            {
                post.ApplyEngagement(counters => counters.WithShares(-1));
            }
        }

        foreach (var bookmark in plan.Bookmarks)
        {
            if (bookmark.Content.Type == CommunityContentType.Post && posts.TryGetValue(bookmark.Content.Id, out var post))
            {
                post.ApplyEngagement(counters => counters.WithBookmarks(-1));
            }

            bookmark.RaiseRemoved();
        }

        // Other members' bookmarks of what goes leave their folders' counts; the member's own folders
        // go whole.
        var memberFolders = plan.Folders.Select(folder => folder.Id).ToHashSet();

        var folderIds = plan.BookmarksOfGoingContent
            .Where(bookmark => bookmark.FolderId is { } folder && !memberFolders.Contains(folder))
            .Select(bookmark => bookmark.FolderId!)
            .Distinct()
            .ToList();

        var folders = folderIds.Count == 0
            ? []
            : await _dbContext.Set<BookmarkFolder>()
                .Where(folder => folderIds.Contains(folder.Id))
                .ToDictionaryAsync(folder => folder.Id, cancellationToken);

        foreach (var bookmark in plan.BookmarksOfGoingContent)
        {
            if (bookmark.FolderId is { } folderId && folders.TryGetValue(folderId, out var folder))
            {
                folder.AdjustItems(-1);
            }
        }

        _dbContext.Set<Share>().RemoveRange(plan.Shares.Concat(plan.SharesOfGoingContent));
        _dbContext.Set<CommunityBookmark>().RemoveRange(plan.Bookmarks.Concat(plan.BookmarksOfGoingContent));
    }

    /// <summary>The posts with these identifiers, tracked, so their counters can move.</summary>
    private async Task<Dictionary<Guid, CommunityPost>> TrackedPostsAsync(
        IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.Distinct().Select(CommunityPostId.From).ToList();

        if (wanted.Count == 0)
        {
            return [];
        }

        return await _dbContext.Set<CommunityPost>().IgnoreQueryFilters()
            .Where(post => wanted.Contains(post.Id))
            .ToDictionaryAsync(post => post.Id.Value, cancellationToken);
    }

    // ── The plan ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Everything the module holds about the member, read and decided once. The preview counts it and
    /// the erasure carries it out, so the two cannot disagree.
    /// </summary>
    private async Task<Plan> PlanAsync(Guid userId, bool tracking, CancellationToken cancellationToken)
    {
        var member = UserId.From(userId);

        // Posts: every one the member wrote, the ones they deleted included.
        var posts = await Read(_dbContext.Set<CommunityPost>().IgnoreQueryFilters()
                .Where(post => post.AuthorId == member), tracking)
            .ToListAsync(cancellationToken);

        var organisation = posts.Where(post => !post.Publisher.IsPersonal).ToList();

        // An organisation's as well: it stays whatever staff decide, and what was reported about it has to wait for
        // that all the same.
        var postsWaiting = await _reviews.StillWaitingAsync(
            userId,
            ModerationContentTypes.CommunityPost,
            posts.Where(post => post.Status == PostStatus.Hidden).Select(post => post.Id.Value).ToList(),
            cancellationToken);
        var purged = posts
            .Where(post => post.Publisher.IsPersonal && !postsWaiting.Contains(post.Id.Value))
            .ToList();

        var purgedIds = purged.Select(post => post.Id.Value).ToHashSet();
        var purgedIdList = purgedIds.ToList();

        // Every comment on a purged post goes with it, whoever wrote it (Q5).
        var commentsOnPurged = purgedIdList.Count == 0
            ? []
            : await Read(_dbContext.Set<Comment>()
                    .Where(comment => comment.Content.Type == CommunityContentType.Post
                                      && purgedIdList.Contains(comment.Content.Id)), tracking)
                .ToListAsync(cancellationToken);

        var onPurged = commentsOnPurged.Select(comment => comment.Id).ToHashSet();

        // The member's comments elsewhere: removed when nothing is beneath, emptied when something is,
        // held when hidden pending review. Deepest first, so what is removed below is known above.
        var memberComments = await Read(_dbContext.Set<Comment>()
                .Where(comment => comment.AuthorId == member), tracking)
            .ToListAsync(cancellationToken);

        var commentsElsewhere = memberComments.Where(comment => !onPurged.Contains(comment.Id)).ToList();
        var commentsWaiting = await _reviews.StillWaitingAsync(
            userId,
            ModerationContentTypes.CommunityComment,
            commentsElsewhere.Where(comment => comment.Status == CommentStatus.Hidden)
                .Select(comment => comment.Id.Value)
                .ToList(),
            cancellationToken);

        var commentsRemoved = new List<Comment>();
        var placeholders = new List<Comment>();
        var removed = new HashSet<CommentId>();

        foreach (var comment in commentsElsewhere
                     .Where(comment => !commentsWaiting.Contains(comment.Id.Value))
                     .OrderByDescending(comment => comment.Depth))
        {
            var prefix = comment.Path + Comment.PathSeparator;

            var beneath = await _dbContext.Set<Comment>().AsNoTracking()
                .Where(candidate => candidate.Path.StartsWith(prefix))
                .Select(candidate => candidate.Id)
                .ToListAsync(cancellationToken);

            if (beneath.TrueForAll(removed.Contains))
            {
                commentsRemoved.Add(comment);
                removed.Add(comment.Id);
            }
            else if (!comment.IsErasedForAuthor)
            {
                placeholders.Add(comment);
            }
        }

        var commentsGoing = commentsOnPurged.Concat(commentsRemoved).ToList();

        // What goes, by content reference: the purged posts and every comment removed.
        var goingPosts = purgedIdList;
        var goingComments = commentsGoing.Select(comment => comment.Id.Value).ToList();
        var goingKeys = goingPosts.Select(id => ContentReference.Create(CommunityContentType.Post, id).Key)
            .Concat(goingComments.Select(id => ContentReference.Create(CommunityContentType.Comment, id).Key))
            .ToHashSet(StringComparer.Ordinal);

        // Reactions: the member's go, except a confirmation or dispute of a post that stays (Q7).
        var memberReactions = await Read(_dbContext.Set<Reaction>()
                .Where(reaction => reaction.UserId == member), tracking)
            .ToListAsync(cancellationToken);

        var alertReactions = memberReactions
            .Where(reaction => !goingKeys.Contains(reaction.Content.Key) && IsAlertConfirmation(reaction))
            .ToList();

        var reactionsWithdrawn = memberReactions
            .Where(reaction => !goingKeys.Contains(reaction.Content.Key) && !IsAlertConfirmation(reaction))
            .ToList();

        var reactionsOnGoing = await Read(OnContent(_dbContext.Set<Reaction>(), goingPosts, goingComments), tracking)
            .ToListAsync(cancellationToken);

        var goingKeyList = goingKeys.ToList();

        var summariesOfGoing = goingKeyList.Count == 0
            ? []
            : await Read(_dbContext.Set<ReactionSummary>()
                    .Where(summary => goingKeyList.Contains(summary.ContentKey)), tracking)
                .ToListAsync(cancellationToken);

        var shares = await Read(_dbContext.Set<Share>().Where(share => share.SharedBy == member), tracking)
            .ToListAsync(cancellationToken);

        var sharesOnGoing = (await Read(OnContent(_dbContext.Set<Share>(), goingPosts, goingComments), tracking)
                .ToListAsync(cancellationToken))
            .Where(share => share.SharedBy != member)
            .ToList();

        var bookmarks = await Read(_dbContext.Set<CommunityBookmark>().Where(bookmark => bookmark.UserId == member), tracking)
            .ToListAsync(cancellationToken);

        var bookmarksOnGoing = (await Read(OnContent(_dbContext.Set<CommunityBookmark>(), goingPosts, goingComments), tracking)
                .ToListAsync(cancellationToken))
            .Where(bookmark => bookmark.UserId != member)
            .ToList();

        var mentionsMade = await Read(_dbContext.Set<Mention>().Where(mention => mention.MentionedBy == member), tracking)
            .ToListAsync(cancellationToken);

        var mentionRecordsOnGoing = (await Read(OnContent(_dbContext.Set<Mention>(), goingPosts, goingComments), tracking)
                .ToListAsync(cancellationToken))
            .Where(mention => mention.MentionedBy != member)
            .ToList();

        var folders = await Read(_dbContext.Set<BookmarkFolder>().Where(folder => folder.OwnerId == member), tracking)
            .ToListAsync(cancellationToken);

        var follows = await Read(_dbContext.Set<Follow>().Where(follow => follow.FollowerId == member), tracking)
            .ToListAsync(cancellationToken);

        var feeds = await Read(_dbContext.Set<FeedSubscription>().Where(feed => feed.UserId == member), tracking)
            .ToListAsync(cancellationToken);

        // Audience rules: one a post that stays still uses is held (Q6), whoever wrote the post.
        var rules = await Read(_dbContext.Set<VisibilityRule>().Where(rule => rule.OwnerId == member), tracking)
            .ToListAsync(cancellationToken);

        var ruleIds = rules.Select(rule => rule.Id).ToList();

        var rulesInUse = ruleIds.Count == 0
            ? []
            : (await _dbContext.Set<CommunityPost>().IgnoreQueryFilters().AsNoTracking()
                    .Where(post => post.Audience.RuleId != null && ruleIds.Contains(post.Audience.RuleId!))
                    .Select(post => new { post.Id, post.Audience.RuleId })
                    .ToListAsync(cancellationToken))
                .Where(use => !purgedIds.Contains(use.Id.Value))
                .Select(use => use.RuleId!)
                .ToHashSet();

        // Poll votes: the member's stay (results do not move); everybody's on a purged poll go.
        var memberVotes = await Read(_dbContext.Set<PollVote>().Where(vote => vote.VoterId == member), tracking)
            .ToListAsync(cancellationToken);

        var purgedPolls = purged.Where(post => post.Poll is not null).Select(post => post.Poll!.Id).ToList();

        var votesOnPurged = purgedPolls.Count == 0
            ? []
            : await Read(_dbContext.Set<PollVote>().Where(vote => purgedPolls.Contains(vote.PollId)), tracking)
                .ToListAsync(cancellationToken);

        var purgedPollSet = purgedPolls.ToHashSet();
        var keptVotes = memberVotes.Count(vote => !purgedPollSet.Contains(vote.PollId));

        var reportsFiled = await _dbContext.Set<ContentReport>().AsNoTracking()
            .CountAsync(report => report.ReporterId == member, cancellationToken);

        var decisions = await _dbContext.Set<ModerationDecision>().AsNoTracking()
            .CountAsync(decision => decision.ContentAuthorId == userId
                && ModerationDecision.ToldToTheAuthor.Contains(decision.Action), cancellationToken);

        // Once nobody can complain any more: every decision and every report about what they published, except about
        // something staff still have in front of them.
        bool IsWaiting(ContentReference content) => content.Type switch
        {
            CommunityContentType.Post => postsWaiting.Contains(content.Id),
            CommunityContentType.Comment => commentsWaiting.Contains(content.Id),
            _ => false
        };

        var complaintsOver = _erasure.IsComplaintsPeriodOver(userId);

        var decisionsGoing = !complaintsOver
            ? []
            : (await Read(_dbContext.Set<ModerationDecision>()
                        .Where(decision => decision.ContentAuthorId == userId), tracking)
                    .ToListAsync(cancellationToken))
                .Where(decision => !IsWaiting(decision.Content))
                .ToList();

        var reportsGoing = !complaintsOver
            ? []
            : (await Read(_dbContext.Set<ContentReport>()
                        .Where(report => report.ContentAuthorId == userId), tracking)
                    .ToListAsync(cancellationToken))
                .Where(report => !IsWaiting(report.Content))
                .ToList();

        var profile = await Read(_dbContext.Set<CommunityMember>().Where(row => row.UserId == member), tracking)
            .FirstOrDefaultAsync(cancellationToken);

        // Mentions of the member in what other members wrote and keep.
        var postsMentioning = (await Read(_dbContext.Set<CommunityPost>().IgnoreQueryFilters()
                    .Where(post => post.Mentions.Any(mention =>
                        mention.Target.Type == MentionTargetType.Member && mention.Target.TargetId == userId)), tracking)
                .ToListAsync(cancellationToken))
            .Where(post => !purgedIds.Contains(post.Id.Value))
            .ToList();

        var removedComments = commentsGoing.Select(comment => comment.Id).ToHashSet();
        var placeholderIds = placeholders.Select(comment => comment.Id).ToHashSet();

        var commentsMentioning = (await Read(_dbContext.Set<Comment>()
                    .Where(comment => comment.Mentions.Any(mention =>
                        mention.Target.Type == MentionTargetType.Member && mention.Target.TargetId == userId)), tracking)
                .ToListAsync(cancellationToken))
            .Where(comment => !removedComments.Contains(comment.Id) && !placeholderIds.Contains(comment.Id))
            .ToList();

        return new Plan
        {
            PurgedPosts = purged,
            PurgedPostIds = purgedIds,
            OrganisationPosts = organisation.Count,
            PostsUnderReview = posts.Count(
                post => post.Publisher.IsPersonal && postsWaiting.Contains(post.Id.Value)),
            CommentsGoing = commentsGoing,
            MemberCommentsRemoved = commentsGoing.Count(comment => comment.AuthorId == member),
            Placeholders = placeholders,
            CommentsUnderReview = commentsWaiting.Count,
            ReactionsWithdrawn = reactionsWithdrawn,
            MemberReactionsOnGoingContent = memberReactions.Count(reaction => goingKeys.Contains(reaction.Content.Key)),
            ReactionsOnGoingContent = reactionsOnGoing,
            AlertReactions = alertReactions.Count,
            SummariesOfGoingContent = summariesOfGoing,
            Shares = shares,
            SharesOfGoingContent = sharesOnGoing,
            Bookmarks = bookmarks,
            BookmarksOfGoingContent = bookmarksOnGoing,
            Folders = folders,
            MentionRecordsGoing = mentionsMade.Concat(mentionRecordsOnGoing).ToList(),
            MentionsMade = mentionsMade.Count,
            Follows = follows,
            FeedSubscriptions = feeds,
            RulesDeleted = rules.Where(rule => !rulesInUse.Contains(rule.Id)).ToList(),
            RulesInUse = rules.Count(rule => rulesInUse.Contains(rule.Id)),
            PollVotesGoing = votesOnPurged,
            PollVotesKept = keptVotes,
            ReportsFiled = reportsFiled,
            DecisionsTold = decisions,
            ComplaintsOver = complaintsOver,
            DecisionsGoing = decisionsGoing,
            ReportsGoing = reportsGoing,
            Profile = profile is not null && NeedsForgetting(profile) ? profile : null,
            PostsMentioning = postsMentioning,
            CommentsMentioning = commentsMentioning,
            MentionsOfMember =
                postsMentioning.Sum(post => post.Mentions.Count(mention => mention.Target.Names(userId)))
                + commentsMentioning.Sum(comment => comment.Mentions.Count(mention => mention.Target.Names(userId)))
        };
    }

    /// <summary>
    /// A confirmation or dispute of a post: the reactions that move whether an alert reads as
    /// community-verified, kept (Q7). On a guide they move nothing of the kind and go like any other.
    /// </summary>
    private static bool IsAlertConfirmation(Reaction reaction) =>
        reaction.Content.Type == CommunityContentType.Post
        && reaction.Sentiment is ReactionSentiment.Corroborating or ReactionSentiment.Disputing;

    private static bool NeedsForgetting(CommunityMember profile) =>
        !string.Equals(profile.DisplayName, MemberProfile.ErasedDisplayName, StringComparison.Ordinal)
        || profile.CountryCode is not null;

    private static IQueryable<T> Read<T>(IQueryable<T> query, bool tracking)
        where T : class =>
        tracking ? query : query.AsNoTracking();

    /// <summary>The rows of one kind that hang off any of these posts or comments.</summary>
    private static IQueryable<Reaction> OnContent(
        IQueryable<Reaction> rows, List<Guid> posts, List<Guid> comments) =>
        rows.Where(row =>
            (row.Content.Type == CommunityContentType.Post && posts.Contains(row.Content.Id))
            || (row.Content.Type == CommunityContentType.Comment && comments.Contains(row.Content.Id)));

    private static IQueryable<Share> OnContent(
        IQueryable<Share> rows, List<Guid> posts, List<Guid> comments) =>
        rows.Where(row =>
            (row.Content.Type == CommunityContentType.Post && posts.Contains(row.Content.Id))
            || (row.Content.Type == CommunityContentType.Comment && comments.Contains(row.Content.Id)));

    private static IQueryable<CommunityBookmark> OnContent(
        IQueryable<CommunityBookmark> rows, List<Guid> posts, List<Guid> comments) =>
        rows.Where(row =>
            (row.Content.Type == CommunityContentType.Post && posts.Contains(row.Content.Id))
            || (row.Content.Type == CommunityContentType.Comment && comments.Contains(row.Content.Id)));

    private static IQueryable<Mention> OnContent(
        IQueryable<Mention> rows, List<Guid> posts, List<Guid> comments) =>
        rows.Where(row =>
            (row.Content.Type == CommunityContentType.Post && posts.Contains(row.Content.Id))
            || (row.Content.Type == CommunityContentType.Comment && comments.Contains(row.Content.Id)));

    private IReadOnlyList<ErasureResult> Results(Plan plan) =>
    [
        Deleted(CommunityPrivacy.PostsDataSet, plan.PurgedPosts.Count),
        Retained(CommunityPrivacy.OrganisationPostsDataSet, plan.OrganisationPosts, CommunityPrivacy.OrganisationPostsReason),
        KeptUntil.ReviewEnds(
            CommunityPrivacy.Module,
            CommunityPrivacy.PostsUnderReviewDataSet,
            plan.PostsUnderReview,
            CommunityPrivacy.UnderReviewReason),
        Deleted(CommunityPrivacy.CommentsDataSet, plan.MemberCommentsRemoved),
        Changed(CommunityPrivacy.RepliedCommentsDataSet, plan.Placeholders.Count),
        KeptUntil.ReviewEnds(
            CommunityPrivacy.Module,
            CommunityPrivacy.CommentsUnderReviewDataSet,
            plan.CommentsUnderReview,
            CommunityPrivacy.UnderReviewReason),
        Deleted(CommunityPrivacy.ReactionsDataSet, plan.ReactionsWithdrawn.Count + plan.MemberReactionsOnGoingContent),
        Retained(CommunityPrivacy.AlertReactionsDataSet, plan.AlertReactions, CommunityPrivacy.AlertReactionsReason),
        Deleted(CommunityPrivacy.SharesDataSet, plan.Shares.Count),
        Deleted(CommunityPrivacy.MentionsMadeDataSet, plan.MentionsMade),
        Deleted(CommunityPrivacy.BookmarksDataSet, plan.Bookmarks.Count),
        Deleted(CommunityPrivacy.BookmarkFoldersDataSet, plan.Folders.Count),
        Deleted(CommunityPrivacy.FollowsDataSet, plan.Follows.Count),
        Deleted(CommunityPrivacy.FeedSubscriptionsDataSet, plan.FeedSubscriptions.Count),
        Deleted(CommunityPrivacy.AudienceRulesDataSet, plan.RulesDeleted.Count),
        Retained(CommunityPrivacy.AudienceRulesInUseDataSet, plan.RulesInUse, CommunityPrivacy.AudienceRulesInUseReason),
        Retained(CommunityPrivacy.PollVotesDataSet, plan.PollVotesKept, CommunityPrivacy.PollVotesReason),
        Retained(CommunityPrivacy.ReportsFiledDataSet, plan.ReportsFiled, CommunityPrivacy.ReportsFiledReason),
        Changed(CommunityPrivacy.ProfileDataSet, plan.Profile is null ? 0 : 1),
        Changed(CommunityPrivacy.MentionsOfYouDataSet, plan.MentionsOfMember),
        plan.ComplaintsOver
            ? Deleted(CommunityPrivacy.ModerationDataSet, plan.DecisionsGoing.Count + plan.ReportsGoing.Count)
            : KeptUntil.ComplaintsPeriodEnds(
                _retention, CommunityPrivacy.Module, CommunityPrivacy.ModerationDataSet, plan.DecisionsTold),
    ];

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(CommunityPrivacy.Module, dataSet,
            count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);

    /// <summary>Anonymised by a change this run made: nothing left to change on the next.</summary>
    private static ErasureResult Changed(string dataSet, int count) =>
        new(CommunityPrivacy.Module, dataSet,
            count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Anonymized, count);

    /// <summary>
    /// Kept as it is, with the reason. Also what is kept unchanged under the member's identifier, which
    /// now shows as a deleted member: nothing in the row is replaced, so it is not "anonymised" in the
    /// contract's sense, and the app shows a retained set's reason where it shows none for an
    /// anonymised one. Still held, so reported on every run.
    /// </summary>
    private static ErasureResult Retained(string dataSet, int count, string reason) =>
        count == 0
            ? new(CommunityPrivacy.Module, dataSet, ErasureOutcome.NothingHeld, 0)
            : new(CommunityPrivacy.Module, dataSet, ErasureOutcome.Retained, count, reason);

    /// <summary>What one erasure of this member will do, read once.</summary>
    private sealed class Plan
    {
        public required List<CommunityPost> PurgedPosts { get; init; }

        public required HashSet<Guid> PurgedPostIds { get; init; }

        public required int OrganisationPosts { get; init; }

        public required int PostsUnderReview { get; init; }

        /// <summary>Every comment removed: all of those on a purged post, and the member's own with nothing beneath.</summary>
        public required List<Comment> CommentsGoing { get; init; }

        public required int MemberCommentsRemoved { get; init; }

        public required List<Comment> Placeholders { get; init; }

        public required int CommentsUnderReview { get; init; }

        /// <summary>The member's reactions on what stays, withdrawn with their counters.</summary>
        public required List<Reaction> ReactionsWithdrawn { get; init; }

        public required int MemberReactionsOnGoingContent { get; init; }

        /// <summary>Every reaction on what goes, the member's included.</summary>
        public required List<Reaction> ReactionsOnGoingContent { get; init; }

        public required int AlertReactions { get; init; }

        public required List<ReactionSummary> SummariesOfGoingContent { get; init; }

        public required List<Share> Shares { get; init; }

        public required List<Share> SharesOfGoingContent { get; init; }

        public required List<CommunityBookmark> Bookmarks { get; init; }

        public required List<CommunityBookmark> BookmarksOfGoingContent { get; init; }

        public required List<BookmarkFolder> Folders { get; init; }

        public required List<Mention> MentionRecordsGoing { get; init; }

        public required int MentionsMade { get; init; }

        public required List<Follow> Follows { get; init; }

        public required List<FeedSubscription> FeedSubscriptions { get; init; }

        public required List<VisibilityRule> RulesDeleted { get; init; }

        public required int RulesInUse { get; init; }

        public required List<PollVote> PollVotesGoing { get; init; }

        public required int PollVotesKept { get; init; }

        public required int ReportsFiled { get; init; }

        /// <summary>The decisions on their content that they were told of. Never how many there are in all.</summary>
        public required int DecisionsTold { get; init; }

        /// <summary>Whether what a complaint could have needed goes now.</summary>
        public required bool ComplaintsOver { get; init; }

        /// <summary>Every decision about what they published, when it does.</summary>
        public required List<ModerationDecision> DecisionsGoing { get; init; }

        /// <summary>Every report about what they published, when it does.</summary>
        public required List<ContentReport> ReportsGoing { get; init; }

        /// <summary>The cached name and country, when they still need forgetting.</summary>
        public required CommunityMember? Profile { get; init; }

        public required List<CommunityPost> PostsMentioning { get; init; }

        public required List<Comment> CommentsMentioning { get; init; }

        public required int MentionsOfMember { get; init; }

        public bool HasWork =>
            PurgedPosts.Count + CommentsGoing.Count + Placeholders.Count + ReactionsWithdrawn.Count
            + ReactionsOnGoingContent.Count + SummariesOfGoingContent.Count + Shares.Count
            + SharesOfGoingContent.Count + Bookmarks.Count + BookmarksOfGoingContent.Count + Folders.Count
            + MentionRecordsGoing.Count + Follows.Count + FeedSubscriptions.Count + RulesDeleted.Count
            + PollVotesGoing.Count + PostsMentioning.Count + CommentsMentioning.Count
            + DecisionsGoing.Count + ReportsGoing.Count > 0
            || Profile is not null;
    }
}

/// <summary>
/// Gives a member back what they published and did in Community — 21 Dec 2026, PR 4a.
/// <para>
/// Their posts with every revision, attachment, hashtag and poll; their comments; the reactions,
/// shares, bookmarks and folders, follows, feed subscriptions and mentions they made; the poll votes
/// they cast; the reports they filed; their audience rules; what was decided about their content, with
/// the reason they were given. Posts and comments they deleted are included and say so: the platform
/// holds them until the erasure. <b>No other member's identifier</b>: a member they followed or mentioned
/// is named as the platform shows them, the recipient of a share is left out, and a vote names the
/// option, not who else chose it.
/// </para>
/// <para>
/// <b>Withheld, with the reason, every time</b> (owner's decision 7): the automated reviews of their
/// content, the moderators' notes on reports and who resolved them, and the reports about their own
/// content and how many there were. Each is emitted whether or not such a record exists. A decision they
/// were not told of is left to the last of them: listed, it would say that there had been a report.
/// </para>
/// </summary>
public sealed class CommunityDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IMemberProfileService _members;

    public CommunityDataExportProvider(DiasporaDbContext dbContext, IMemberProfileService members)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(members);

        _dbContext = dbContext;
        _members = members;
    }

    public string Module => CommunityPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var posts = await _dbContext.Set<CommunityPost>().IgnoreQueryFilters().AsNoTracking()
            .Where(post => post.AuthorId == member)
            .OrderBy(post => post.CreatedAt)
            .ToListAsync(cancellationToken);

        var ruleIds = posts.Where(post => post.Audience.RuleId is not null)
            .Select(post => post.Audience.RuleId!)
            .Distinct()
            .ToList();

        var comments = await _dbContext.Set<Comment>().AsNoTracking()
            .Where(comment => comment.AuthorId == member)
            .OrderBy(comment => comment.CreatedAt)
            .ToListAsync(cancellationToken);

        var reactions = await _dbContext.Set<Reaction>().AsNoTracking()
            .Where(reaction => reaction.UserId == member)
            .OrderBy(reaction => reaction.ReactedAt)
            .ToListAsync(cancellationToken);

        var shares = await _dbContext.Set<Share>().AsNoTracking()
            .Where(share => share.SharedBy == member)
            .OrderBy(share => share.SharedAt)
            .ToListAsync(cancellationToken);

        var folders = await _dbContext.Set<BookmarkFolder>().AsNoTracking()
            .Where(folder => folder.OwnerId == member)
            .OrderBy(folder => folder.Position)
            .ToListAsync(cancellationToken);

        var bookmarks = await _dbContext.Set<CommunityBookmark>().AsNoTracking()
            .Where(bookmark => bookmark.UserId == member)
            .OrderBy(bookmark => bookmark.SavedAt)
            .ToListAsync(cancellationToken);

        var follows = await _dbContext.Set<Follow>().AsNoTracking()
            .Where(follow => follow.FollowerId == member)
            .OrderBy(follow => follow.FollowedAt)
            .ToListAsync(cancellationToken);

        var feeds = await _dbContext.Set<FeedSubscription>().AsNoTracking()
            .Where(feed => feed.UserId == member)
            .OrderBy(feed => feed.Position)
            .ToListAsync(cancellationToken);

        var mentions = await _dbContext.Set<Mention>().AsNoTracking()
            .Where(mention => mention.MentionedBy == member)
            .OrderBy(mention => mention.MentionedAt)
            .ToListAsync(cancellationToken);

        var votes = await _dbContext.Set<PollVote>().AsNoTracking()
            .Where(vote => vote.VoterId == member)
            .OrderBy(vote => vote.CastAt)
            .ToListAsync(cancellationToken);

        var pollIds = votes.Select(vote => vote.PollId).Distinct().ToList();

        var polls = pollIds.Count == 0
            ? []
            : await _dbContext.Set<CommunityPost>().IgnoreQueryFilters().AsNoTracking()
                .Where(post => post.Poll != null && pollIds.Contains(post.Poll.Id))
                .Select(post => new { PostId = post.Id, post.Poll })
                .ToListAsync(cancellationToken);

        var reports = await _dbContext.Set<ContentReport>().AsNoTracking()
            .Where(report => report.ReporterId == member)
            .OrderBy(report => report.ReportedAt)
            .ToListAsync(cancellationToken);

        var decisions = await _dbContext.Set<ModerationDecision>().AsNoTracking()
            .Where(decision => decision.ContentAuthorId == userId
                && ModerationDecision.ToldToTheAuthor.Contains(decision.Action))
            .OrderBy(decision => decision.DecidedAt)
            .ToListAsync(cancellationToken);

        var rules = await _dbContext.Set<VisibilityRule>().AsNoTracking()
            .Where(rule => rule.OwnerId == member || ruleIds.Contains(rule.Id))
            .ToListAsync(cancellationToken);

        // Members they followed or mentioned, named as the platform names them, never by identifier.
        var people = await NamesAsync(
            follows.Where(follow => follow.TargetType == FollowTargetType.Member).Select(follow => follow.TargetId)
                .Concat(mentions.Where(mention => mention.TargetType == MentionTargetType.Member)
                    .Select(mention => mention.TargetId)),
            cancellationToken);

        var folderNames = folders.ToDictionary(folder => folder.Id, folder => folder.Name);
        var ruleNames = rules.ToDictionary(rule => rule.Id, rule => rule.Name);
        var pollsById = polls.Where(entry => entry.Poll is not null)
            .ToDictionary(entry => entry.Poll!.Id, entry => (entry.PostId, Poll: entry.Poll!));

        return
        [
            Section(CommunityPrivacy.PostsDataSet, posts.Select(post => PostRecord(post, ruleNames))),
            Section(CommunityPrivacy.PostRevisionsDataSet,
                posts.SelectMany(post => post.Revisions.OrderBy(revision => revision.RevisionNumber)
                    .Select(RevisionRecord))),
            Section(CommunityPrivacy.CommentsDataSet, comments.Select(CommentRecord)),
            Section(CommunityPrivacy.ReactionsDataSet, reactions.Select(ReactionRecord)),
            Section(CommunityPrivacy.SharesDataSet, shares.Select(ShareRecord)),
            Section(CommunityPrivacy.BookmarksDataSet, bookmarks.Select(bookmark => BookmarkRecord(bookmark, folderNames))),
            Section(CommunityPrivacy.BookmarkFoldersDataSet, folders.Select(FolderRecord)),
            Section(CommunityPrivacy.FollowsDataSet, follows.Select(follow => FollowRecord(follow, people))),
            Section(CommunityPrivacy.FeedSubscriptionsDataSet, feeds.Select(FeedRecord)),
            Section(CommunityPrivacy.MentionsMadeDataSet, mentions.Select(mention => MentionRecord(mention, people))),
            Section(CommunityPrivacy.PollVotesDataSet, votes.Select(vote => VoteRecord(vote, pollsById))),
            Section(CommunityPrivacy.ReportsFiledDataSet, reports.Select(ReportRecord)),
            Section(CommunityPrivacy.ModerationDataSet, decisions.Select(DecisionRecord)),
            Section(CommunityPrivacy.AudienceRulesDataSet,
                rules.Where(rule => rule.OwnerId == member).Select(RuleRecord)),
            ExportSection.Withheld(
                CommunityPrivacy.Module, CommunityPrivacy.AutomatedReviewsDataSet, CommunityPrivacy.AutomatedReviewsReason),
            ExportSection.Withheld(
                CommunityPrivacy.Module, CommunityPrivacy.ModeratorNotesDataSet, CommunityPrivacy.ModeratorNotesReason),
            ExportSection.Withheld(
                CommunityPrivacy.Module, CommunityPrivacy.ReportsAboutYouDataSet, CommunityPrivacy.ReportsAboutYouReason),
        ];
    }

    private async Task<Dictionary<Guid, string>> NamesAsync(
        IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.Where(id => id != Guid.Empty).Distinct().Select(UserId.From).ToList();

        if (wanted.Count == 0)
        {
            return [];
        }

        var profiles = await _members.ResolveAsync(wanted, cancellationToken);

        return profiles.ToDictionary(entry => entry.Key, entry => entry.Value.DisplayName);
    }

    private static Dictionary<string, object?> PostRecord(
        CommunityPost post, Dictionary<VisibilityRuleId, string> ruleNames) =>
        new(StringComparer.Ordinal)
        {
            ["postId"] = post.Id.Value,
            ["title"] = post.Title,
            ["body"] = post.Body.Value,
            ["category"] = post.Category.ToString(),
            ["urgency"] = post.Urgency.ToString(),
            ["status"] = post.Status.ToString(),
            ["type"] = post.ContentType.ToString(),
            ["publishedAs"] = post.Publisher.IsPersonal
                ? null
                : new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["kind"] = post.Publisher.Type.ToString(),
                    ["name"] = post.Publisher.DisplayName,
                },
            ["createdAt"] = post.CreatedAt,
            ["publishedAt"] = post.PublishedAt,
            ["editedAt"] = post.EditedAt,
            ["expiresAt"] = post.ExpiresAt,
            ["closedAt"] = post.ClosedAt,
            ["deletedAt"] = post.DeletedAt,
            ["audience"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["level"] = post.Audience.Level.ToString(),
                ["countryCode"] = post.Audience.CountryCode,
                ["rule"] = post.Audience.RuleId is { } rule ? ruleNames.GetValueOrDefault(rule) : null,
            },
            ["location"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["countryCode"] = post.Location.CountryCode,
                ["area"] = post.Location.AreaName,
                ["city"] = post.Location.CityName,
                ["latitude"] = post.Location.Latitude,
                ["longitude"] = post.Location.Longitude,
                ["affectedRadiusMetres"] = post.AffectedRadiusMetres,
            },
            ["attachments"] = post.Attachments
                .Select(attachment => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["kind"] = attachment.Kind.ToString(),
                    ["mediaId"] = attachment.MediaId?.Value,
                    ["caption"] = attachment.Caption,
                    ["linkUrl"] = attachment.LinkUrl,
                    ["linkTitle"] = attachment.LinkTitle,
                })
                .ToList(),
            ["hashtags"] = post.Hashtags.OrderBy(hashtag => hashtag.Position).Select(hashtag => hashtag.Slug).ToList(),
            ["poll"] = post.Poll is { } poll ? PollRecord(poll) : null,
            ["verificationStatus"] = post.VerificationStatus.ToString(),
            ["counts"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["comments"] = post.Counters.CommentCount,
                ["reactions"] = post.Counters.ReactionCount,
                ["shares"] = post.Counters.ShareCount,
                ["bookmarks"] = post.Counters.BookmarkCount,
            },
        };

    private static Dictionary<string, object?> PollRecord(Poll poll) =>
        new(StringComparer.Ordinal)
        {
            ["question"] = poll.Question,
            ["allowsMultiple"] = poll.AllowsMultiple,
            ["status"] = poll.Status.ToString(),
            ["closesAt"] = poll.ClosesAt,
            ["totalVotes"] = poll.TotalVotes,
            ["voterCount"] = poll.VoterCount,
            ["options"] = poll.Options
                .Select(option => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["label"] = option.Label,
                    ["votes"] = option.VoteCount,
                })
                .ToList(),
        };

    private static Dictionary<string, object?> RevisionRecord(PostRevision revision) =>
        new(StringComparer.Ordinal)
        {
            ["postId"] = revision.PostId.Value,
            ["revisionNumber"] = revision.RevisionNumber,
            ["title"] = revision.Title,
            ["body"] = revision.Body,
            ["changeSummary"] = revision.ChangeSummary,
            ["editedAt"] = revision.CreatedAt,
        };

    private static Dictionary<string, object?> CommentRecord(Comment comment) =>
        new(StringComparer.Ordinal)
        {
            ["commentId"] = comment.Id.Value,
            ["contentType"] = comment.Content.Type.ToString(),
            ["contentId"] = comment.Content.Id,
            ["parentCommentId"] = comment.ParentCommentId?.Value,
            ["body"] = comment.Body.Value,
            ["status"] = comment.Status.ToString(),
            ["isEdited"] = comment.IsEdited,
            ["createdAt"] = comment.CreatedAt,
            ["editedAt"] = comment.EditedAt,
            ["attachmentMediaId"] = comment.AttachmentMediaId?.Value,
        };

    private static Dictionary<string, object?> ReactionRecord(Reaction reaction) =>
        new(StringComparer.Ordinal)
        {
            ["contentType"] = reaction.Content.Type.ToString(),
            ["contentId"] = reaction.Content.Id,
            ["reaction"] = reaction.ReactionKey,
            ["reactedAt"] = reaction.ReactedAt,
        };

    private static Dictionary<string, object?> ShareRecord(Share share) =>
        new(StringComparer.Ordinal)
        {
            ["contentType"] = share.Content.Type.ToString(),
            ["contentId"] = share.Content.Id,
            ["kind"] = share.Target.Kind.ToString(),
            ["destination"] = share.Target.Destination,
            ["message"] = share.Message,
            ["sharedAt"] = share.SharedAt,
        };

    private static Dictionary<string, object?> BookmarkRecord(
        CommunityBookmark bookmark, Dictionary<BookmarkFolderId, string> folderNames) =>
        new(StringComparer.Ordinal)
        {
            ["contentType"] = bookmark.Content.Type.ToString(),
            ["contentId"] = bookmark.Content.Id,
            ["folder"] = bookmark.FolderId is { } folder ? folderNames.GetValueOrDefault(folder) : null,
            ["note"] = bookmark.Note,
            ["savedAt"] = bookmark.SavedAt,
        };

    private static Dictionary<string, object?> FolderRecord(BookmarkFolder folder) =>
        new(StringComparer.Ordinal)
        {
            ["name"] = folder.Name,
            ["glyph"] = folder.Glyph,
            ["createdAt"] = folder.CreatedAt,
        };

    private static Dictionary<string, object?> FollowRecord(Follow follow, Dictionary<Guid, string> people) =>
        new(StringComparer.Ordinal)
        {
            ["targetType"] = follow.TargetType.ToString(),
            ["target"] = follow.TargetType == FollowTargetType.Member
                ? people.GetValueOrDefault(follow.TargetId)
                : follow.TargetId.ToString("D"),
            ["isMuted"] = follow.IsMuted,
            ["followedAt"] = follow.FollowedAt,
        };

    private static Dictionary<string, object?> FeedRecord(FeedSubscription feed) =>
        new(StringComparer.Ordinal)
        {
            ["feed"] = feed.FeedKey,
            ["label"] = feed.Label,
            ["ranking"] = feed.RankingKey,
            ["filters"] = feed.Filters,
            ["notifications"] = feed.NotificationsEnabled,
            ["createdAt"] = feed.CreatedAt,
        };

    private static Dictionary<string, object?> MentionRecord(Mention mention, Dictionary<Guid, string> people) =>
        new(StringComparer.Ordinal)
        {
            ["contentType"] = mention.Content.Type.ToString(),
            ["contentId"] = mention.Content.Id,
            ["targetType"] = mention.TargetType.ToString(),
            ["target"] = mention.TargetType == MentionTargetType.Member
                ? people.GetValueOrDefault(mention.TargetId)
                : mention.TargetId.ToString("D"),
            ["mentionedAt"] = mention.MentionedAt,
        };

    private static Dictionary<string, object?> VoteRecord(
        PollVote vote, Dictionary<PollId, (CommunityPostId PostId, Poll Poll)> polls)
    {
        var found = polls.TryGetValue(vote.PollId, out var entry);

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["postId"] = found ? entry.PostId.Value : null,
            ["question"] = found ? entry.Poll.Question : null,
            ["option"] = found ? entry.Poll.Options.FirstOrDefault(option => option.Id == vote.OptionId)?.Label : null,
            ["castAt"] = vote.CastAt,
        };
    }

    private static Dictionary<string, object?> ReportRecord(ContentReport report) =>
        new(StringComparer.Ordinal)
        {
            ["contentType"] = report.Content.Type.ToString(),
            ["contentId"] = report.Content.Id,
            ["reason"] = report.Reason.ToString(),
            ["description"] = report.Description,
            ["evidenceUrl"] = report.EvidenceUrl,
            ["status"] = report.Status.ToString(),
            ["reportedAt"] = report.ReportedAt,
            ["resolvedAt"] = report.ResolvedAt,
        };

    /// <summary>What the notice said. Who decided, and whether a report led to it, stay with the safety team.</summary>
    private static Dictionary<string, object?> DecisionRecord(ModerationDecision decision) =>
        new(StringComparer.Ordinal)
        {
            ["contentType"] = decision.Content.Type.ToString(),
            ["contentId"] = decision.Content.Id,
            ["decision"] = decision.Action.ToString(),
            ["reason"] = decision.Reason,
            ["decidedAt"] = decision.DecidedAt,
        };

    private static Dictionary<string, object?> RuleRecord(VisibilityRule rule) =>
        new(StringComparer.Ordinal)
        {
            ["name"] = rule.Name,
            ["baseLevel"] = rule.BaseLevel.ToString(),
            ["isShared"] = rule.IsShared,
            ["clauses"] = rule.Clauses
                .Select(clause => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["kind"] = clause.Kind,
                    ["value"] = clause.Value,
                })
                .ToList(),
        };

    private static ExportSection Section(string dataSet, IEnumerable<Dictionary<string, object?>> records) =>
        new(CommunityPrivacy.Module, dataSet, [.. records]);
}
