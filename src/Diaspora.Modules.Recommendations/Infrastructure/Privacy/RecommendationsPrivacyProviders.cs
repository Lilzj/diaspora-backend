using Diaspora.Contracts.Identity.V1;
using Diaspora.Modules.Recommendations.Application.Mapping;
using Diaspora.Modules.Recommendations.Contracts.V1.Responses;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Feedback;
using Diaspora.Modules.Recommendations.Domain.Preferences;
using Diaspora.Modules.Recommendations.Domain.Profiles;
using Diaspora.Modules.Recommendations.Domain.Sets;
using Diaspora.Modules.Recommendations.Domain.Signals;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Recommendations.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class RecommendationsPrivacy
{
    public const string Module = RecommendationsModuleMetadata.Name;

    public const string SignalsDataSet = "activity signals";
    public const string ProfileDataSet = "what your suggestions are based on";
    public const string SettingsDataSet = "your choices about suggestions";
    public const string FeedbackDataSet = "recommendation feedback";
    public const string SetsDataSet = "recommendations shown";
    public const string WithdrawnDataSet = "copies of your pages that are no longer shown";
}

/// <summary>
/// Erases what the platform learned about a member to recommend things to them — 21 Dec 2026.
/// <para>
/// <b>All of it is the member's, so all of it goes:</b> the activity signals, the profile built from
/// them, the settings the member chose, the feedback they gave on cards, and the pages of
/// recommendations they were shown. The first four go through the module's own per-member deletes,
/// which remove through the change tracker and take the rows each aggregate owns with them. The pages
/// are soft-deletable, so the set repository purges them (<see cref="IErasurePurge"/>); a remove would
/// only have hidden every item and reason.
/// </para>
/// <para>
/// <b>Left alone</b> (owner's decision R1): candidates that mirror the member's own content — their
/// listing, their guide. They are the owning module's content seen from here, and leave when that module
/// retires them; deleting them from this side would hide content another module still shows.
/// </para>
/// <para>
/// <b>Once it has retired them, they go (23 Dec 2026).</b> A withdrawn candidate is shown to nobody and
/// keeps its title and summary, so there is nothing left to hide and something left to delete. Those
/// withdrawn before the erasure go here. Those the erasure itself has withdrawn arrive as events after this
/// has run, and <c>CandidateProjector.WithdrawAsync</c> deletes them then.
/// </para>
/// <para>
/// A <see cref="PublisherBadge"/> says of a shop or a landlord's page whether its check stands, and nothing of
/// anybody. The pruning sweep deletes it once the last candidate is gone.
/// </para>
/// <para>
/// Nothing writes about the member afterwards: the signal store refuses an erased member, and with no
/// signals left the profile sweep has nothing to rebuild a profile from.
/// </para>
/// </summary>
public sealed class RecommendationsDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly ISignalRepository _signals;
    private readonly IPersonalizationProfileRepository _profiles;
    private readonly IPersonalizationPreferenceRepository _preferences;
    private readonly IRecommendationFeedbackRepository _feedback;
    private readonly IRecommendationSetRepository _sets;
    private readonly IRecommendationCandidateRepository _candidates;

    public RecommendationsDataErasureProvider(
        DiasporaDbContext dbContext,
        ISignalRepository signals,
        IPersonalizationProfileRepository profiles,
        IPersonalizationPreferenceRepository preferences,
        IRecommendationFeedbackRepository feedback,
        IRecommendationSetRepository sets,
        IRecommendationCandidateRepository candidates)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(signals);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(feedback);
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentNullException.ThrowIfNull(candidates);

        _dbContext = dbContext;
        _signals = signals;
        _profiles = profiles;
        _preferences = preferences;
        _feedback = feedback;
        _sets = sets;
        _candidates = candidates;
    }

    public string Module => RecommendationsPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var signals = await _dbContext.Set<UserSignal>().IgnoreQueryFilters()
            .CountAsync(row => row.UserId == member, cancellationToken);

        var profiles = await _dbContext.Set<PersonalizationProfile>().IgnoreQueryFilters()
            .CountAsync(row => row.UserId == member, cancellationToken);

        var settings = await _dbContext.Set<PersonalizationPreference>().IgnoreQueryFilters()
            .CountAsync(row => row.UserId == member, cancellationToken);

        var feedback = await _dbContext.Set<RecommendationFeedback>().IgnoreQueryFilters()
            .CountAsync(row => row.UserId == member, cancellationToken);

        var sets = await _dbContext.Set<RecommendationSet>().IgnoreQueryFilters()
            .CountAsync(row => row.UserId == member, cancellationToken);

        var withdrawn = await _dbContext.Set<RecommendationCandidate>().IgnoreQueryFilters()
            .CountAsync(row => row.OwnerUserId == member && !row.IsActive, cancellationToken);

        return Results(signals, profiles, settings, feedback, sets, withdrawn);
    }

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        int signals = 0, feedback = 0, sets = 0, withdrawn = 0;
        bool profile = false, settings = false;

        // One phase. Every delete below is staged on the shared context and none raises an event, so
        // the single save commits them together — and a failure part-way lets go of all of them.
        await _dbContext.SaveStagedAsync(
            async () =>
            {
                signals = await _signals.DeleteForUserAsync(member, cancellationToken);
                profile = await _profiles.DeleteForUserAsync(member, cancellationToken);
                settings = await _preferences.DeleteForUserAsync(member, cancellationToken);
                feedback = await _feedback.DeleteForUserAsync(member, cancellationToken);
                sets = await _sets.DeleteForUserAsync(member, cancellationToken);
                withdrawn = await _candidates.DeleteWithdrawnForOwnerAsync(member, cancellationToken);
            },
            cancellationToken);

        return Results(signals, profile ? 1 : 0, settings ? 1 : 0, feedback, sets, withdrawn);
    }

    private static ErasureResult[] Results(
        int signals, int profiles, int settings, int feedback, int sets, int withdrawn) =>
    [
        Deleted(RecommendationsPrivacy.SignalsDataSet, signals),
        Deleted(RecommendationsPrivacy.ProfileDataSet, profiles),
        Deleted(RecommendationsPrivacy.SettingsDataSet, settings),
        Deleted(RecommendationsPrivacy.FeedbackDataSet, feedback),
        Deleted(RecommendationsPrivacy.SetsDataSet, sets),
        Deleted(RecommendationsPrivacy.WithdrawnDataSet, withdrawn),
    ];

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(RecommendationsPrivacy.Module, dataSet,
            count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);
}

/// <summary>
/// Gives a member back what shapes their recommendations — 21 Dec 2026.
/// <para>
/// <b>As the member already sees it.</b> The settings and the profile are the views the settings and
/// "what we think you like" screens already show (<c>GET /preferences</c>, <c>GET /profile</c>), built by
/// the same mapper, so the download says nothing the member could not already read and leaves out
/// nothing they could. The activity signals are the moments behind the profile — what kind, from where,
/// about what, on which screen, when — without the weight the platform gave each. Feedback is what the
/// member said about a card. The pages they were shown carry the score, strategy and reason each card
/// already displayed.
/// </para>
/// <para>
/// Candidates are not here: they mirror other modules' content, which those modules export.
/// </para>
/// </summary>
public sealed class RecommendationsDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IMemberOnboarding _onboarding;

    public RecommendationsDataExportProvider(DiasporaDbContext dbContext, IMemberOnboarding onboarding)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(onboarding);
        _dbContext = dbContext;
        _onboarding = onboarding;
    }

    public string Module => RecommendationsPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var settings = await _dbContext.Set<PersonalizationPreference>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.UserId == member)
            .ToListAsync(cancellationToken);

        var profiles = await _dbContext.Set<PersonalizationProfile>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.UserId == member)
            .ToListAsync(cancellationToken);

        var hasCompletedOnboarding = await _onboarding.HasCompletedAsync(userId, cancellationToken);

        var signals = await _dbContext.Set<UserSignal>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.UserId == member)
            .OrderBy(row => row.OccurredAt)
            .ToListAsync(cancellationToken);

        var feedback = await _dbContext.Set<RecommendationFeedback>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.UserId == member)
            .OrderBy(row => row.OccurredAt)
            .ToListAsync(cancellationToken);

        var sets = await _dbContext.Set<RecommendationSet>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.UserId == member)
            .OrderBy(row => row.GeneratedAt)
            .ToListAsync(cancellationToken);

        return
        [
            Section(RecommendationsPrivacy.SettingsDataSet,
                settings.Select(row => SettingsRecord(RecommendationMapper.ToResponse(row)))),
            Section(RecommendationsPrivacy.ProfileDataSet,
                profiles.Select(row => ProfileRecord(
                    RecommendationMapper.ToResponse(row, hasCompletedOnboarding)))),
            Section(RecommendationsPrivacy.SignalsDataSet, signals.Select(SignalRecord)),
            Section(RecommendationsPrivacy.FeedbackDataSet, feedback.Select(FeedbackRecord)),
            Section(RecommendationsPrivacy.SetsDataSet, sets.Select(SetRecord)),
        ];
    }

    private static Dictionary<string, object?> SettingsRecord(PersonalizationPreferencesResponse view) =>
        new(StringComparer.Ordinal)
        {
            ["isPersonalizationEnabled"] = view.IsPersonalizationEnabled,
            ["shareActivitySignals"] = view.ShareActivitySignals,
            ["preferredLanguage"] = view.PreferredLanguage,
            ["preferredCountryCode"] = view.PreferredCountryCode,
            ["categories"] = view.Categories
                .Select(category => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["categoryKey"] = category.CategoryKey,
                    ["targetType"] = category.TargetType,
                    ["isMuted"] = category.IsMuted,
                })
                .ToList(),
            ["blockedTargets"] = view.BlockedTargets
                .Select(block => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["targetType"] = block.TargetType,
                    ["targetId"] = block.TargetId,
                    ["blockedAt"] = block.BlockedAt,
                })
                .ToList(),
            ["surfaces"] = view.Surfaces
                .Select(surface => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["surface"] = surface.Surface,
                    ["isEnabled"] = surface.IsEnabled,
                })
                .ToList(),
            ["favoriteLocations"] = view.FavoriteLocations
                .Select(location => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["scope"] = location.Scope,
                    ["key"] = location.Key,
                    ["displayName"] = location.DisplayName,
                })
                .ToList(),
        };

    private static Dictionary<string, object?> ProfileRecord(PersonalizationProfileResponse view) =>
        new(StringComparer.Ordinal)
        {
            ["completeness"] = view.Completeness,
            ["isColdStart"] = view.IsColdStart,
            ["signalCount"] = view.SignalCount,
            ["preferredLanguage"] = view.PreferredLanguage,
            ["primaryCountryCode"] = view.PrimaryCountryCode,
            ["primaryCityName"] = view.PrimaryCityName,
            ["primaryNeighborhoodName"] = view.PrimaryNeighborhoodName,
            ["isVerified"] = view.IsVerified,
            ["hasCompletedOnboarding"] = view.HasCompletedOnboarding,
            ["interests"] = view.Interests
                .Select(interest => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["kind"] = interest.Kind,
                    ["key"] = interest.Key,
                    ["affinity"] = interest.Affinity,
                    ["observationCount"] = interest.ObservationCount,
                    ["isExplicit"] = interest.IsExplicit,
                    ["lastObservedAt"] = interest.LastObservedAt,
                })
                .ToList(),
            ["locations"] = view.Locations
                .Select(location => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["scope"] = location.Scope,
                    ["key"] = location.Key,
                    ["displayName"] = location.DisplayName,
                    ["affinity"] = location.Affinity,
                    ["isPrimary"] = location.IsPrimary,
                })
                .ToList(),
            ["activity"] = view.Activity
                .Select(activity => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["targetType"] = activity.TargetType,
                    ["viewCount"] = activity.ViewCount,
                    ["saveCount"] = activity.SaveCount,
                    ["applyCount"] = activity.ApplyCount,
                    ["transactCount"] = activity.TransactCount,
                    ["dismissCount"] = activity.DismissCount,
                    ["lastActivityAt"] = activity.LastActivityAt,
                })
                .ToList(),
            ["lastSignalAt"] = view.LastSignalAt,
            ["lastBuiltAt"] = view.LastBuiltAt,
            ["lastRebuiltAt"] = view.LastRebuiltAt,
        };

    private static Dictionary<string, object?> SignalRecord(UserSignal signal) =>
        new(StringComparer.Ordinal)
        {
            ["kind"] = signal.Kind.ToString(),
            ["source"] = signal.Source.ToString(),
            ["targetType"] = signal.TargetType?.ToString(),
            ["targetId"] = signal.TargetId,
            ["key"] = signal.Key,
            ["surface"] = signal.Surface?.ToString(),
            ["occurredAt"] = signal.OccurredAt,
        };

    private static Dictionary<string, object?> FeedbackRecord(RecommendationFeedback feedback) =>
        new(StringComparer.Ordinal)
        {
            ["kind"] = feedback.Kind.ToString(),
            ["targetType"] = feedback.Target.TargetType.ToString(),
            ["targetId"] = feedback.Target.TargetId,
            ["surface"] = feedback.Surface.ToString(),
            ["occurredAt"] = feedback.OccurredAt,
            ["hiddenUntil"] = feedback.SuppressedUntil,
        };

    private static Dictionary<string, object?> SetRecord(RecommendationSet set) =>
        new(StringComparer.Ordinal)
        {
            ["surface"] = set.Surface.ToString(),
            ["generatedAt"] = set.GeneratedAt,
            ["items"] = set.Items
                .OrderBy(item => item.Position)
                .Select(item => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["position"] = item.Position,
                    ["targetType"] = item.Target.TargetType.ToString(),
                    ["targetId"] = item.Target.TargetId,
                    ["score"] = item.Score,
                    ["strategy"] = item.PrimaryStrategyKey,
                    ["reason"] = item.Explanation.FallbackText,
                    ["reasonCode"] = item.Explanation.ReasonCode.ToString(),
                })
                .ToList(),
        };

    private static ExportSection Section(
        string dataSet, IEnumerable<Dictionary<string, object?>> records) =>
        new(RecommendationsPrivacy.Module, dataSet, [.. records]);
}
