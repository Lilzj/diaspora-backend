using Diaspora.Contracts.Media.V1;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Modules.Guides.Application.Services;
using Diaspora.Modules.Guides.Domain.Analytics;
using Diaspora.Modules.Guides.Domain.Authors;
using Diaspora.Modules.Guides.Domain.Drafts;
using Diaspora.Modules.Guides.Domain.Enums;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Guides.Domain.Suggestions;
using Diaspora.Modules.Guides.Domain.Versions;
using Diaspora.Modules.Guides.Domain.Votes;
using Diaspora.Modules.Media.Integration;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

// The kernel's legacy identifier bag also declares a GuideId; the module's own is the one meant.
using GuideId = Diaspora.Modules.Guides.Domain.Identifiers.GuideId;

namespace Diaspora.Modules.Guides.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class GuidesPrivacy
{
    public const string Module = GuidesModuleMetadata.Name;

    public const string GuidesDataSet = "guides";
    public const string GuidesBuiltOnDataSet = "guides other members contributed to";
    public const string UngrantedChecksDataSet = "checks without a badge on guides that stay";
    public const string GuidesUnderReviewDataSet = "guides under review";
    public const string VersionsDataSet = "guide versions";
    public const string DraftsDataSet = "guide drafts";
    public const string SuggestionsDataSet = "suggestions you made";
    public const string VotesDataSet = "helpful votes";
    public const string StandingDataSet = "author standing and badges";
    public const string ModerationNotesDataSet = "moderation notes you wrote";
    public const string ModerationNotesWithheldDataSet = "moderation notes on your guides";
    public const string ModerationStateWithheldDataSet = "moderation state and flags on your guides";

    /// <summary>The owner's words for content Q13 holds (21 Dec 2026).</summary>
    public const string UnderReviewReason = "Under review; deleted when the review ends.";

    public const string GuidesBuiltOnReason =
        "Another member's suggestion is part of them, so they stay; they show you as a deleted member.";

    public const string SuggestionsReason =
        "Kept on the guides they were made to, word for word; any still pending was withdrawn. They show you as a deleted member.";

    public const string ModerationNotesReason =
        "Notes written as staff belong to the guides' editorial record, and stay with it.";

    public const string ModerationNotesWithheldReason =
        "Moderators' notes are the safety team's private record.";

    public const string ModerationStateWithheldReason =
        "Whether a guide is flagged or hidden for review, and why, is the safety team's record.";
}

/// <summary>
/// Erases the guides a member wrote and what they did to other members' guides — 21 Dec 2026, PR 4a.
/// <para>
/// <b>A guide they wrote alone goes for good</b>, deleted ones included: archived first if it is
/// published, then marked deleted — the events Trust and the recommendation candidates react to, saved
/// in a phase of their own while the guide can still be read for its author — then its stored files
/// are erased and it is purged, sections, blocks, tags, media and provider references and moderation
/// notes by cascade. Its versions, analytics and drafts have no foreign key and are deleted by name,
/// and so are every member's suggestions and votes on it (Q5): the thread goes with the guide.
/// </para>
/// <para>
/// <b>A guide another member built on stays</b> — one with a suggestion of theirs accepted — under the
/// member's identifier, which shows as "Deleted member". A guide hidden pending review is held until the
/// review ends (Q13, applied here as Community applies it: by the module's own moderation state). A guide has one
/// state for "hidden to be looked at" and "taken down for good", so whether anybody still has to decide is asked of
/// <see cref="IErasureReviews"/>; when nobody has, it goes like the others (23 Dec 2026).
/// </para>
/// <para>
/// <b>What moderators wrote about a guide that stays goes when nobody can complain any more</b>
/// (<see cref="IErasureContext.IsComplaintsPeriodOver"/>).
/// </para>
/// <para>
/// <b>What a reviewer wrote about a guide that stays goes (23 Dec 2026)</b>, with the check it was about: the
/// sentence was for the author, and is often about them. A badge the guide was granted stays with it
/// (<see cref="Guide.ForgetUngrantedCheck"/>).
/// </para>
/// <para>
/// <b>Their suggestions on other guides stay</b>, word for word (Q12); a pending one is withdrawn
/// through the guide's own rule, which records the decision. <b>Their helpful votes go</b>, each
/// taking its count off the guide and its analytics (Q7). Their drafts go. Their author standing and
/// badges — a copy of Trust's facts — go, and a Trust fact delivered afterwards no longer re-creates
/// them. Moderation notes they wrote as staff stay with the guides' editorial record.
/// </para>
/// <para>
/// A kept data set reports the same on every run, as a retained one does.
/// </para>
/// </summary>
public sealed class GuidesDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IErasurePurge _purge;
    private readonly IMediaAttachments _media;
    private readonly IErasureReviews _reviews;
    private readonly IErasureContext _erasure;
    private readonly IClock _clock;

    public GuidesDataErasureProvider(
        DiasporaDbContext dbContext,
        IErasurePurge purge,
        IMediaAttachments media,
        IErasureReviews reviews,
        IErasureContext erasure,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(purge);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(reviews);
        ArgumentNullException.ThrowIfNull(erasure);
        ArgumentNullException.ThrowIfNull(clock);

        _dbContext = dbContext;
        _purge = purge;
        _media = media;
        _reviews = reviews;
        _erasure = erasure;
        _clock = clock;
    }

    public string Module => GuidesPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Results(await PlanAsync(UserId.From(userId), tracking: false, cancellationToken));

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);
        var plan = await PlanAsync(member, tracking: true, cancellationToken);

        if (plan.Purged.Any(IsPublished))
        {
            await ArchiveAsync(member, plan, cancellationToken);
        }

        if (plan.HasWork)
        {
            await DeleteAsync(member, plan, cancellationToken);
        }

        return Results(plan);
    }

    /// <summary>
    /// The first phase: every published guide that goes is archived, and the save sends the archive
    /// out while the guide can still be read for its author — as an author retiring their own guide.
    /// </summary>
    private Task ArchiveAsync(UserId member, Plan plan, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        return _dbContext.SaveStagedAsync(
            () =>
            {
                foreach (var guide in plan.Purged.Where(IsPublished))
                {
                    guide.Archive(now, member);
                }

                return Task.CompletedTask;
            },
            cancellationToken);
    }

    /// <summary>The second phase: files, then the deletes, the votes' counts and the withdrawals.</summary>
    private async Task DeleteAsync(UserId member, Plan plan, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        await _dbContext.SaveStagedAsync(
            async () =>
            {
                // Outside effects first: the stored files of every guide that goes.
                foreach (var guide in plan.Purged)
                {
                    await _media.EraseForOwnerAsync(MediaOwnerType.Guide, guide.Id.Value, cancellationToken);
                }

                // A vote on a guide that stays takes its count off the guide and its analytics.
                var counted = plan.Votes.Where(vote => !plan.PurgedIds.Contains(vote.GuideId)).ToList();
                var countedGuides = counted.Select(vote => vote.GuideId).Distinct().ToList();

                var guides = countedGuides.Count == 0
                    ? []
                    : await _dbContext.Set<Guide>().IgnoreQueryFilters()
                        .Where(guide => countedGuides.Contains(guide.Id))
                        .ToDictionaryAsync(guide => guide.Id, cancellationToken);

                var analytics = countedGuides.Count == 0
                    ? []
                    : await _dbContext.Set<GuideAnalytics>()
                        .Where(row => countedGuides.Contains(row.GuideId))
                        .ToDictionaryAsync(row => row.GuideId, cancellationToken);

                foreach (var vote in counted)
                {
                    if (guides.TryGetValue(vote.GuideId, out var guide))
                    {
                        GuideEngagementService.WithdrawVote(guide, analytics.GetValueOrDefault(vote.GuideId), vote.Kind);
                    }
                }

                foreach (var suggestion in plan.SuggestionsKept.Where(suggestion =>
                             suggestion.Status == GuideSuggestionStatus.Open))
                {
                    suggestion.Withdraw(member, now);
                }

                plan.WithUngrantedCheck.ForEach(guide => guide.ForgetUngrantedCheck());

                _dbContext.RemoveRange(plan.NotesAbout);
                _dbContext.Set<GuideVote>().RemoveRange(plan.Votes.Concat(plan.VotesOnPurged));
                _dbContext.Set<GuideSuggestion>().RemoveRange(plan.SuggestionsOnPurged);
                _dbContext.Set<GuideDraftSnapshot>().RemoveRange(plan.Drafts);
                _dbContext.Set<GuideVersion>().RemoveRange(plan.Versions);
                _dbContext.Set<GuideAnalytics>().RemoveRange(plan.AnalyticsOfPurged);
                _dbContext.Set<GuideAuthorStanding>().RemoveRange(plan.Standings);

                // The removal event first — Trust takes back what each guide earned, and the
                // recommendations stop offering it — then the real delete, owned rows by cascade.
                foreach (var guide in plan.Purged.Where(guide => !guide.IsDeleted))
                {
                    guide.MarkDeleted(now, userId: null);
                }

                _purge.PurgeRange(plan.Purged);
            },
            cancellationToken);
    }

    private async Task<Plan> PlanAsync(UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var guides = await Read(_dbContext.Set<Guide>().IgnoreQueryFilters()
                .Where(guide => guide.AuthorId == member), tracking)
            .ToListAsync(cancellationToken);

        var guideIds = guides.Select(guide => guide.Id).ToList();

        // Built on: another member's suggestion to it was accepted.
        var builtOn = guideIds.Count == 0
            ? []
            : (await _dbContext.Set<GuideSuggestion>().AsNoTracking()
                    .Where(suggestion => guideIds.Contains(suggestion.GuideId)
                                         && suggestion.Status == GuideSuggestionStatus.Accepted
                                         && suggestion.AuthorId != member)
                    .Select(suggestion => suggestion.GuideId)
                    .ToListAsync(cancellationToken))
                .ToHashSet();

        var kept = guides.Where(guide => builtOn.Contains(guide.Id)).ToList();
        // Of the kept ones too: one of those stays whatever staff decide, and what they wrote about it must wait for
        // that all the same.
        var waiting = await _reviews.StillWaitingAsync(
            member.Value,
            ModerationContentTypes.Guide,
            guides.Where(guide => guide.ModerationState == GuideModerationState.Hidden)
                .Select(guide => guide.Id.Value)
                .ToList(),
            cancellationToken);
        var underReview = guides.Except(kept).Where(guide => waiting.Contains(guide.Id.Value)).ToList();
        var purged = guides.Except(kept).Except(underReview).ToList();

        var purgedIds = purged.Select(guide => guide.Id).ToHashSet();
        var purgedList = purgedIds.ToList();

        var versions = purgedList.Count == 0
            ? []
            : await Read(_dbContext.Set<GuideVersion>()
                    .Where(version => purgedList.Contains(version.GuideId)), tracking)
                .ToListAsync(cancellationToken);

        var analytics = purgedList.Count == 0
            ? []
            : await Read(_dbContext.Set<GuideAnalytics>()
                    .Where(row => purgedList.Contains(row.GuideId)), tracking)
                .ToListAsync(cancellationToken);

        var drafts = await Read(_dbContext.Set<GuideDraftSnapshot>()
                .Where(draft => draft.SavedBy == member || purgedList.Contains(draft.GuideId)), tracking)
            .ToListAsync(cancellationToken);

        // Suggestions: every member's on a guide that goes, go with it; the member's elsewhere stay.
        var suggestions = await Read(_dbContext.Set<GuideSuggestion>()
                .Where(suggestion => suggestion.AuthorId == member || purgedList.Contains(suggestion.GuideId)), tracking)
            .ToListAsync(cancellationToken);

        var votes = await Read(_dbContext.Set<GuideVote>()
                .Where(vote => vote.VoterId == member), tracking)
            .ToListAsync(cancellationToken);

        var votesOnPurged = purgedList.Count == 0
            ? []
            : (await Read(_dbContext.Set<GuideVote>()
                    .Where(vote => purgedList.Contains(vote.GuideId)), tracking)
                .ToListAsync(cancellationToken))
                .Where(vote => vote.VoterId != member)
                .ToList();

        var standings = await Read(_dbContext.Set<GuideAuthorStanding>()
                .Where(standing => standing.UserId == member), tracking)
            .ToListAsync(cancellationToken);

        // Notes the member wrote as staff on guides that stay.
        var notes = (await _dbContext.Set<Guide>().IgnoreQueryFilters().AsNoTracking()
                .Where(guide => guide.ModerationNotes.Any(note => note.AuthorId == member))
                .ToListAsync(cancellationToken))
            .Where(guide => !purgedIds.Contains(guide.Id))
            .Sum(guide => guide.ModerationNotes.Count(note => note.AuthorId == member));

        var complaintsOver = _erasure.IsComplaintsPeriodOver(member.Value);

        return new Plan
        {
            ComplaintsOver = complaintsOver,
            NotesAbout = complaintsOver
                ? kept.Where(guide => !waiting.Contains(guide.Id.Value))
                    .SelectMany(guide => guide.ModerationNotes)
                    .ToList()
                : [],
            Purged = purged,
            PurgedIds = purgedIds,
            BuiltOn = kept.Count,
            WithUngrantedCheck = kept.Where(guide => guide.HoldsAnUngrantedCheck).ToList(),
            UnderReview = underReview.Count,
            Versions = versions,
            AnalyticsOfPurged = analytics,
            Drafts = drafts,
            SuggestionsKept = suggestions
                .Where(suggestion => suggestion.AuthorId == member && !purgedIds.Contains(suggestion.GuideId))
                .ToList(),
            SuggestionsOnPurged = suggestions.Where(suggestion => purgedIds.Contains(suggestion.GuideId)).ToList(),
            Votes = votes,
            VotesOnPurged = votesOnPurged,
            Standings = standings,
            ModerationNotes = notes
        };
    }

    private static bool IsPublished(Guide guide) =>
        !guide.IsDeleted && guide.Status == GuideStatus.Published;

    private static IQueryable<T> Read<T>(IQueryable<T> query, bool tracking)
        where T : class =>
        tracking ? query : query.AsNoTracking();

    private static IReadOnlyList<ErasureResult> Results(Plan plan) =>
    [
        Deleted(GuidesPrivacy.GuidesDataSet, plan.Purged.Count),
        Kept(GuidesPrivacy.GuidesBuiltOnDataSet, plan.BuiltOn, ErasureOutcome.Retained, GuidesPrivacy.GuidesBuiltOnReason),
        Deleted(GuidesPrivacy.UngrantedChecksDataSet, plan.WithUngrantedCheck.Count),
        KeptUntil.ReviewEnds(
            GuidesPrivacy.Module, GuidesPrivacy.GuidesUnderReviewDataSet, plan.UnderReview, GuidesPrivacy.UnderReviewReason),
        Deleted(GuidesPrivacy.VersionsDataSet, plan.Versions.Count),
        Deleted(GuidesPrivacy.DraftsDataSet, plan.Drafts.Count),
        Kept(GuidesPrivacy.SuggestionsDataSet, plan.SuggestionsKept.Count, ErasureOutcome.Retained, GuidesPrivacy.SuggestionsReason),
        Deleted(GuidesPrivacy.VotesDataSet, plan.Votes.Count),
        Deleted(GuidesPrivacy.StandingDataSet, plan.Standings.Count),
        Kept(GuidesPrivacy.ModerationNotesDataSet, plan.ModerationNotes, ErasureOutcome.Retained, GuidesPrivacy.ModerationNotesReason),
        .. KeptUntil.SafetyRecordsThatGo(GuidesPrivacy.Module, plan.ComplaintsOver ? plan.NotesAbout.Count : null),
    ];

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(GuidesPrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);

    /// <summary>
    /// Kept as it is, with the reason: retained, including what stays unchanged under the member's
    /// identifier (nothing in it is replaced, and the app shows a retained set's reason). Still held, so
    /// reported on every run.
    /// </summary>
    private static ErasureResult Kept(string dataSet, int count, ErasureOutcome outcome, string reason) =>
        count == 0
            ? new(GuidesPrivacy.Module, dataSet, ErasureOutcome.NothingHeld, 0)
            : new(GuidesPrivacy.Module, dataSet, outcome, count, reason);

    /// <summary>What one erasure of this member will do, read once.</summary>
    private sealed class Plan
    {
        public required List<Guide> Purged { get; init; }

        public required HashSet<GuideId> PurgedIds { get; init; }

        public required int BuiltOn { get; init; }

        /// <summary>Those another member built on that carry a check which gave them no badge.</summary>
        public required List<Guide> WithUngrantedCheck { get; init; }

        public required int UnderReview { get; init; }

        public required List<GuideVersion> Versions { get; init; }

        public required List<GuideAnalytics> AnalyticsOfPurged { get; init; }

        public required List<GuideDraftSnapshot> Drafts { get; init; }

        public required List<GuideSuggestion> SuggestionsKept { get; init; }

        public required List<GuideSuggestion> SuggestionsOnPurged { get; init; }

        public required List<GuideVote> Votes { get; init; }

        public required List<GuideVote> VotesOnPurged { get; init; }

        public required List<GuideAuthorStanding> Standings { get; init; }

        public required int ModerationNotes { get; init; }

        public required bool ComplaintsOver { get; init; }

        /// <summary>What moderators wrote about the guides that stay. Empty while a complaint may need it.</summary>
        public required List<GuideModerationNote> NotesAbout { get; init; }

        public bool HasWork =>
            Purged.Count + Versions.Count + AnalyticsOfPurged.Count + Drafts.Count
            + SuggestionsOnPurged.Count + Votes.Count + VotesOnPurged.Count + Standings.Count
            + WithUngrantedCheck.Count + NotesAbout.Count > 0
            || SuggestionsKept.Exists(suggestion => suggestion.Status == GuideSuggestionStatus.Open);
    }
}

/// <summary>
/// Gives a member back the guides they wrote and what they did to others' — 21 Dec 2026, PR 4a.
/// <para>
/// Each guide with its sections and blocks, tags, status, language, dates, engagement counts and what became
/// of its check, with what the reviewer wrote to them; every published version with its full snapshot; the
/// drafts they saved; the suggestions they made, with the author's decision; their helpful votes; their author
/// standing and badges. Guides they deleted are included and say so.
/// </para>
/// <para>
/// <b>Withheld, with the reason, every time</b> (owner's decision 7): the moderators' notes on their
/// guides, and the moderation state and flags.
/// </para>
/// </summary>
public sealed class GuidesDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public GuidesDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        _dbContext = dbContext;
    }

    public string Module => GuidesPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var guides = await _dbContext.Set<Guide>().IgnoreQueryFilters().AsNoTracking()
            .Where(guide => guide.AuthorId == member)
            .OrderBy(guide => guide.CreatedAt)
            .ToListAsync(cancellationToken);

        var guideIds = guides.Select(guide => guide.Id).ToList();

        var versions = guideIds.Count == 0
            ? []
            : await _dbContext.Set<GuideVersion>().AsNoTracking()
                .Where(version => guideIds.Contains(version.GuideId))
                .OrderBy(version => version.PublishedAt)
                .ToListAsync(cancellationToken);

        var drafts = await _dbContext.Set<GuideDraftSnapshot>().AsNoTracking()
            .Where(draft => draft.SavedBy == member)
            .OrderBy(draft => draft.SavedAt)
            .ToListAsync(cancellationToken);

        var suggestions = await _dbContext.Set<GuideSuggestion>().AsNoTracking()
            .Where(suggestion => suggestion.AuthorId == member)
            .OrderBy(suggestion => suggestion.CreatedAt)
            .ToListAsync(cancellationToken);

        var votes = await _dbContext.Set<GuideVote>().AsNoTracking()
            .Where(vote => vote.VoterId == member)
            .OrderBy(vote => vote.CreatedAt)
            .ToListAsync(cancellationToken);

        var standings = await _dbContext.Set<GuideAuthorStanding>().AsNoTracking()
            .Where(standing => standing.UserId == member)
            .ToListAsync(cancellationToken);

        return
        [
            Section(GuidesPrivacy.GuidesDataSet, guides.Select(GuideRecord)),
            Section(GuidesPrivacy.VersionsDataSet, versions.Select(VersionRecord)),
            Section(GuidesPrivacy.DraftsDataSet, drafts.Select(DraftRecord)),
            Section(GuidesPrivacy.SuggestionsDataSet, suggestions.Select(SuggestionRecord)),
            Section(GuidesPrivacy.VotesDataSet, votes.Select(VoteRecord)),
            Section(GuidesPrivacy.StandingDataSet, standings.Select(StandingRecord)),
            ExportSection.Withheld(
                GuidesPrivacy.Module, GuidesPrivacy.ModerationNotesWithheldDataSet, GuidesPrivacy.ModerationNotesWithheldReason),
            ExportSection.Withheld(
                GuidesPrivacy.Module, GuidesPrivacy.ModerationStateWithheldDataSet, GuidesPrivacy.ModerationStateWithheldReason),
        ];
    }

    private static Dictionary<string, object?> GuideRecord(Guide guide) =>
        new(StringComparer.Ordinal)
        {
            ["guideId"] = guide.Id.Value,
            ["title"] = guide.Title.Value,
            ["summary"] = guide.Summary?.Summary,
            ["status"] = guide.Status.ToString(),
            ["visibility"] = guide.Visibility.ToString(),
            ["language"] = guide.Language.Code,
            ["category"] = guide.CategoryKey,
            ["createdAt"] = guide.CreatedAt,
            ["publishedAt"] = guide.PublishedAt,
            ["firstPublishedAt"] = guide.FirstPublishedAt,
            ["archivedAt"] = guide.ArchivedAt,
            ["deletedAt"] = guide.DeletedAt,
            ["currentVersion"] = guide.CurrentVersion,
            ["verification"] = guide.TrustMark.State.ToString(),
            ["verificationBadge"] = guide.TrustMark.Badge,
            ["verificationReason"] = guide.TrustMark.Reason,
            ["verifiedAt"] = guide.TrustMark.VerifiedAt,
            ["verificationChangedAt"] = guide.TrustMark.ChangedAt,
            ["tags"] = guide.Tags.OrderBy(tag => tag.Order).Select(tag => tag.Slug).ToList(),
            ["sections"] = guide.Sections
                .OrderBy(section => section.Order)
                .Select(section => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["title"] = section.Title,
                    ["blocks"] = section.Blocks
                        .OrderBy(block => block.Order)
                        .Select(block => new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["kind"] = block.Kind.ToString(),
                            ["content"] = block.Content,
                            ["mediaId"] = block.MediaId,
                        })
                        .ToList(),
                })
                .ToList(),
            ["engagement"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["views"] = guide.Engagement.Views,
                ["uniqueViews"] = guide.Engagement.UniqueViews,
                ["helpful"] = guide.Engagement.HelpfulCount,
                ["notHelpful"] = guide.Engagement.NotHelpfulCount,
                ["bookmarks"] = guide.Engagement.BookmarkCount,
                ["shares"] = guide.Engagement.ShareCount,
                ["comments"] = guide.Engagement.CommentCount,
            },
        };

    private static Dictionary<string, object?> VersionRecord(GuideVersion version) =>
        new(StringComparer.Ordinal)
        {
            ["guideId"] = version.GuideId.Value,
            ["versionNumber"] = version.VersionNumber,
            ["title"] = version.Title,
            ["summary"] = version.Summary,
            ["revisionNotes"] = version.RevisionNotes,
            ["publishedAt"] = version.PublishedAt,
            ["snapshot"] = version.ContentSnapshot,
        };

    private static Dictionary<string, object?> DraftRecord(GuideDraftSnapshot draft) =>
        new(StringComparer.Ordinal)
        {
            ["guideId"] = draft.GuideId.Value,
            ["savedAt"] = draft.SavedAt,
            ["snapshot"] = draft.Snapshot,
        };

    private static Dictionary<string, object?> SuggestionRecord(GuideSuggestion suggestion) =>
        new(StringComparer.Ordinal)
        {
            ["guideId"] = suggestion.GuideId.Value,
            ["sectionId"] = suggestion.TargetSectionId,
            ["proposedText"] = suggestion.ProposedContent,
            ["rationale"] = suggestion.Rationale,
            ["status"] = suggestion.Status.ToString(),
            ["createdAt"] = suggestion.CreatedAt,
            ["decidedAt"] = suggestion.DecidedAt,
            ["decisionNote"] = suggestion.DecisionNote,
        };

    private static Dictionary<string, object?> VoteRecord(GuideVote vote) =>
        new(StringComparer.Ordinal)
        {
            ["guideId"] = vote.GuideId.Value,
            ["vote"] = vote.Kind.ToString(),
            ["castAt"] = vote.CreatedAt,
        };

    private static Dictionary<string, object?> StandingRecord(GuideAuthorStanding standing) =>
        new(StringComparer.Ordinal)
        {
            ["approvedContributor"] = standing.IsApprovedContributor,
            ["communityGuide"] = standing.IsCommunityGuide,
            ["trustLevel"] = standing.TrustLevel,
            ["badges"] = standing.Badges
                .Select(badge => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["badge"] = badge.Badge,
                    ["countryCode"] = badge.CountryCode,
                    ["awardedAt"] = badge.AwardedAt,
                })
                .ToList(),
            ["updatedAt"] = standing.UpdatedAt,
        };

    private static ExportSection Section(string dataSet, IEnumerable<Dictionary<string, object?>> records) =>
        new(GuidesPrivacy.Module, dataSet, [.. records]);
}
