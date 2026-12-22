using Diaspora.Modules.Analytics.Application.Services;
using Diaspora.Modules.Analytics.Domain.Dimensions;
using Diaspora.Modules.Analytics.Domain.Enums;
using Diaspora.Modules.Analytics.Domain.Events;
using Diaspora.Modules.Analytics.Domain.Exports;
using Diaspora.Modules.Analytics.Domain.Reports;
using Diaspora.Modules.Analytics.Domain.Repositories;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Analytics.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class AnalyticsPrivacy
{
    public const string Module = AnalyticsModuleMetadata.Name;

    public const string ReportsDataSet = "saved analytics reports";
    public const string ExportsDataSet = "analytics exports";
    public const string ActivityDataSet = "activity recorded";
    public const string ContentDetailsDataSet = "details of your posts, guides and businesses kept for reporting";
}

/// <summary>
/// Erases what Analytics holds about a member: their saved reports and exports, everything recorded
/// about what they did, and the reporting copy of their posts and guides (21 Dec 2026, PR 4a).
/// <para>
/// <b>The activity store, which nothing erased before.</b> Every fact about something the member did is
/// stored under their actor key — a keyed hash of their identifier, never the identifier itself. The
/// key is computed here exactly as ingestion computes it (<see cref="AnalyticsActorHasher"/>) and every
/// row under it is deleted through <see cref="IAnalyticsEventHousekeeping.DeleteForActorAsync"/>, the
/// erasure path the repository has always named and nothing ever called; the rows are not
/// soft-deletable, so its tracked remove is a real delete. Ingestion refuses a fact about anything an
/// erased member does afterwards, so the key starts no new trail.
/// </para>
/// <para>
/// <b>What other members did stays</b>, the rows where the member is only the owner of what somebody
/// else viewed, saved or shared: they record the other member's activity, and the owner is a plain
/// identifier that now resolves to "Deleted member" (rule 6, Q6). Those rows' deduplication keys embed
/// the owner's identifier for profile-style facts — the subject of a profile view — and stay with them.
/// </para>
/// <para>
/// <b>The content dimension keeps a copy of each item's title</b> — guides, events, organisations,
/// listings, jobs, homes and providers; a post's is empty — beside its owner, category, country and
/// publication date, to label reports. The rows for the member's guides and personal posts go: those
/// are what this erasure's Community and Guides providers purge. They run after this one (name order
/// within the content stage), so the rule is by owner and kind rather than by what was actually purged:
/// a guide others built on, or a post held for review, loses its reporting label too, which costs a
/// title on a leaderboard and attributes the item's later views to nobody. A post published for an
/// organisation keeps its row, which carries the organisation. Other kinds of content are their
/// modules' to settle, in later erasures.
/// </para>
/// </summary>
public sealed class AnalyticsDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IAnalyticsEventHousekeeping _events;
    private readonly AnalyticsActorHasher _hasher;

    public AnalyticsDataErasureProvider(
        DiasporaDbContext dbContext, IAnalyticsEventHousekeeping events, AnalyticsActorHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(hasher);

        _dbContext = dbContext;
        _events = events;
        _hasher = hasher;
    }

    public string Module => AnalyticsPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var actorKey = _hasher.Hash(userId);

        return Results(
            await Reports(userId).CountAsync(cancellationToken),
            await Exports(userId).CountAsync(cancellationToken),
            await Activity(actorKey).CountAsync(cancellationToken),
            await Dimensions(userId).CountAsync(cancellationToken));
    }

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var actorKey = _hasher.Hash(userId);

        var reports = await Reports(userId).ToListAsync(cancellationToken);
        var exports = await Exports(userId).ToListAsync(cancellationToken);
        var dimensions = await Dimensions(userId).ToListAsync(cancellationToken);
        var activity = await Activity(actorKey).CountAsync(cancellationToken);

        if (reports.Count + exports.Count + dimensions.Count + activity > 0)
        {
            // One phase. Nothing here raises an event, and the activity rows are removed through the
            // repository's own erasure path, which stages and does not save.
            await _dbContext.SaveStagedAsync(
                async () =>
                {
                    _dbContext.Set<AnalyticsSavedReport>().RemoveRange(reports);
                    _dbContext.Set<AnalyticsExport>().RemoveRange(exports);
                    _dbContext.Set<AnalyticsContentDimension>().RemoveRange(dimensions);

                    activity = await _events.DeleteForActorAsync(actorKey, cancellationToken);
                },
                cancellationToken);
        }

        return Results(reports.Count, exports.Count, activity, dimensions.Count);
    }

    private IQueryable<AnalyticsSavedReport> Reports(Guid userId) =>
        _dbContext.Set<AnalyticsSavedReport>().IgnoreQueryFilters()
            .Where(report => report.OwnerUserId == userId);

    private IQueryable<AnalyticsExport> Exports(Guid userId) =>
        _dbContext.Set<AnalyticsExport>().IgnoreQueryFilters()
            .Where(export => export.OwnerUserId == userId);

    private IQueryable<AnalyticsEvent> Activity(string actorKey) =>
        _dbContext.Set<AnalyticsEvent>().IgnoreQueryFilters()
            .Where(row => row.ActorKey == actorKey);

    /// <summary>
    /// The reporting copy of the member's guides, personal posts and businesses. See the summary. A business
    /// since 22 Dec 2026: its title is its name, and a page listed as a person is called by theirs.
    /// </summary>
    private IQueryable<AnalyticsContentDimension> Dimensions(Guid userId) =>
        _dbContext.Set<AnalyticsContentDimension>().IgnoreQueryFilters()
            .Where(row => row.OwnerUserId == userId
                          && (row.ContentType == AnalyticsContentType.Guide
                              || row.ContentType == AnalyticsContentType.Provider
                              || (row.ContentType == AnalyticsContentType.Post && row.CommunityId == null)));

    private static ErasureResult[] Results(int reports, int exports, int activity, int dimensions) =>
    [
        Outcome(AnalyticsPrivacy.ReportsDataSet, reports),
        Outcome(AnalyticsPrivacy.ExportsDataSet, exports),
        Outcome(AnalyticsPrivacy.ActivityDataSet, activity),
        Outcome(AnalyticsPrivacy.ContentDetailsDataSet, dimensions),
    ];

    private static ErasureResult Outcome(string dataSet, int count) =>
        new(AnalyticsPrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);
}

/// <summary>
/// Gives a member back what Analytics holds of theirs (21 Dec 2026, PR 4a): the reports they saved,
/// the exports they asked for, and their own activity — what they did, when and where.
/// <para>
/// <b>No key and no hash</b>: not the actor key their activity is stored under, not a row's
/// deduplication key, not an export's download token. Nor another member's identifier — the owner of
/// what they looked at is left out — nor an export's file, which is the platform's report about their
/// content rather than something they contributed and is downloadable from the export itself until it
/// expires.
/// </para>
/// </summary>
public sealed class AnalyticsDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly AnalyticsActorHasher _hasher;

    public AnalyticsDataExportProvider(DiasporaDbContext dbContext, AnalyticsActorHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(hasher);

        _dbContext = dbContext;
        _hasher = hasher;
    }

    public string Module => AnalyticsPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var actorKey = _hasher.Hash(userId);

        var reports = await _dbContext.Set<AnalyticsSavedReport>().AsNoTracking()
            .Where(report => report.OwnerUserId == userId)
            .OrderBy(report => report.CreatedAt)
            .ToListAsync(cancellationToken);

        var exports = await _dbContext.Set<AnalyticsExport>().AsNoTracking()
            .Where(export => export.OwnerUserId == userId)
            .OrderBy(export => export.RequestedAt)
            .ToListAsync(cancellationToken);

        var activity = await _dbContext.Set<AnalyticsEvent>().AsNoTracking()
            .Where(row => row.ActorKey == actorKey)
            .OrderBy(row => row.OccurredAt)
            .Select(row => new { row.EventType, row.ContentType, row.ContentId, row.OccurredAt, row.Surface, row.CountryCode })
            .ToListAsync(cancellationToken);

        return
        [
            new ExportSection(AnalyticsPrivacy.Module, AnalyticsPrivacy.ReportsDataSet,
            [
                .. reports.Select(report => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["name"] = report.Name,
                    ["description"] = report.Description,
                    ["definition"] = report.DefinitionJson,
                    ["visualization"] = report.Visualization,
                    ["sharing"] = report.Sharing,
                    ["favorite"] = report.IsFavorite,
                    ["createdAt"] = report.CreatedAt,
                    ["updatedAt"] = report.UpdatedAt,
                })
            ]),
            new ExportSection(AnalyticsPrivacy.Module, AnalyticsPrivacy.ExportsDataSet,
            [
                .. exports.Select(export => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["format"] = export.Format,
                    ["definition"] = export.DefinitionJson,
                    ["status"] = export.Status.ToString(),
                    ["requestedAt"] = export.RequestedAt,
                    ["completedAt"] = export.CompletedAt,
                    ["expiresAt"] = export.ExpiresAt,
                    ["sizeBytes"] = export.SizeBytes,
                    ["failureReason"] = export.FailureReason,
                })
            ]),
            new ExportSection(AnalyticsPrivacy.Module, AnalyticsPrivacy.ActivityDataSet,
            [
                .. activity.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["what"] = row.EventType,
                    ["contentType"] = row.ContentType == AnalyticsContentType.Unknown ? null : row.ContentType.ToString(),
                    ["contentId"] = row.ContentId,
                    ["when"] = row.OccurredAt,
                    ["where"] = row.Surface,
                    ["countryCode"] = row.CountryCode,
                })
            ]),
        ];
    }
}
