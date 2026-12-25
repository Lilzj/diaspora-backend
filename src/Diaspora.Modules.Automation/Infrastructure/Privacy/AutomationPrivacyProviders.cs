using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.Runs;
using Diaspora.Modules.Automation.Domain.SavedSearches;
using Diaspora.Modules.Automation.Domain.Scheduling;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Automation.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class AutomationPrivacy
{
    /// <summary>
    /// <b>The name the module is registered under, exactly</b> — <c>AutomationDefinition</c>, not
    /// <c>Automation</c>. A receipt lists every registered module that no provider answered for, by
    /// name, so a provider reporting any other name would leave this module listed as not covered.
    /// </summary>
    public const string Module = AutomationModuleMetadata.Name;

    public const string AutomationsDataSet = "automations";
    public const string RunsDataSet = "automation runs";
    public const string OccurrencesDataSet = "scheduled automation runs";
    public const string RemindersDataSet = "reminders";
    public const string SavedSearchesDataSet = "saved searches";
    public const string SavedSearchMatchesDataSet = "saved search matches";
    public const string SharedAutomationsDataSet = "community and organisation automations you created or changed";
    public const string SharedRemindersDataSet = "reminders shared with other members";
    public const string SharedChangesDataSet = "changes you made to community and organisation automations";

    public const string SharedAutomationsReason =
        "They belong to the community or organisation, and stay with it. One that runs under you stops "
        + "the next time it would run, until somebody there turns it on again. Their history records your "
        + "changes under the community's or organisation's name, not yours.";

    /// <summary>Why a shared reminder that concerned nobody else is called off.</summary>
    public const string NobodyLeftReason = "Nobody it concerned is a member any more.";
}

/// <summary>
/// Erases a member's automations and everything that runs on their behalf — 21 Dec 2026.
/// <para>
/// <b>What is the member's goes:</b> the automations they own (with their conditions, actions and
/// history, which the database cascades), their runs (with the outcomes, likewise), the occurrences
/// scheduled for them, their reminders, and their saved searches. What those searches and automations found
/// for them goes as well.
/// Runs, occurrences and matches have no foreign key to what they belong to, so each is deleted by
/// name: an occurrence left behind is one the scheduler could pick up for an automation that no longer
/// exists. Runs and occurrences are found by owner as well as by automation, so those of an automation
/// the member deleted earlier go too.
/// </para>
/// <para>
/// <b>Not through <c>DeleteAutomationCommandHandler</c>.</b> It publishes
/// <c>AutomationLifecycleChanged</c>, which Analytics turns into a fresh event about the member — after
/// Analytics' own erasure has already run. Nothing here publishes anything.
/// </para>
/// <para>
/// <b>What a community or organisation owns stays</b>, unchanged. An automation the
/// member wrote or changed for one keeps their identifier as its creator and in its history; it points
/// at the anonymised account, which shows as a deleted member (rule 6 on <c>IDataErasureProvider</c>).
/// <b>One that runs as them does not go on running</b> (22 Dec 2026): their authority went with their
/// membership, so the engine switches it off the next time it would run (the authority re-check in
/// <c>AutomationEngine</c>) and tells whoever runs the group. That is meant, and the receipt says so:
/// nobody else has agreed to send what it sends, until one of them turns it on. Whose authority it ran on
/// is kept with the rest, and has to be: emptied, that column means "its creator", who may still be there
/// and never agreed to take it back.
/// <b>There is no name to take out.</b> A history entry captures the label of the scope it was made in
/// — for these, the community's or the organisation's own name, never the member's — so rewriting it
/// would remove nothing of the member's and make the community's history say "a deleted member" did
/// what its own name did. They are reported as kept, with the reason, on every run, because they are.
/// </para>
/// <para>
/// <b>Shared reminders</b> (owner's decision A1): the member's identifiers are taken out of every dated
/// subject the platform will look at again on several watchers' behalf; one left concerning nobody is
/// cancelled, because an empty audience would mean everybody.
/// </para>
/// <para>
/// No row here is soft-deletable or audit-stamped, so a tracked remove is a real delete and there are
/// no stamps to clear.
/// </para>
/// </summary>
public sealed class AutomationDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IClock _clock;

    public AutomationDataErasureProvider(DiasporaDbContext dbContext, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(clock);

        _dbContext = dbContext;
        _clock = clock;
    }

    public string Module => AutomationPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        // Counted through the very queries the erasure reads, so the two cannot disagree.
        var own = await OwnAutomations(userId)
            .AsNoTracking()
            .Select(row => new { row.Id, row.OwnerId })
            .ToListAsync(cancellationToken);

        var automationIds = own.Select(row => row.Id).ToList();
        var ownerIds = OwnerIds(userId, own.Select(row => row.OwnerId));

        var savedSearchIds = await SavedSearches(member)
            .AsNoTracking()
            .Select(row => row.Id)
            .ToListAsync(cancellationToken);

        return Results(
            automations: own.Count,
            runs: await Runs(ownerIds, automationIds).CountAsync(cancellationToken),
            occurrences: await Occurrences(ownerIds, automationIds).CountAsync(cancellationToken),
            reminders: await Reminders(member).CountAsync(cancellationToken),
            savedSearches: savedSearchIds.Count,
            matches: await Matches(savedSearchIds, automationIds).CountAsync(cancellationToken),
            shared: await SharedAutomations(member).CountAsync(cancellationToken),
            sharedReminders: (await SharedRemindersAsync(ownerIds, tracked: false, cancellationToken)).Count);
    }

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        // Everything read first, tracked, with the rows each aggregate owns.
        var automations = await OwnAutomations(userId)
            .Include(row => row.Conditions)
            .Include(row => row.Actions)
            .Include(row => row.Audit)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        var automationIds = automations.Select(row => row.Id).ToList();
        var ownerIds = OwnerIds(userId, automations.Select(row => row.OwnerId));

        var runs = await Runs(ownerIds, automationIds)
            .Include(row => row.ConditionOutcomes)
            .Include(row => row.ActionOutcomes)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        var occurrences = await Occurrences(ownerIds, automationIds).ToListAsync(cancellationToken);
        var reminders = await Reminders(member).ToListAsync(cancellationToken);
        var savedSearches = await SavedSearches(member).ToListAsync(cancellationToken);

        var matches = await Matches([.. savedSearches.Select(row => row.Id)], automationIds)
            .ToListAsync(cancellationToken);

        // Counted, and left as they are. See the class summary.
        var shared = await SharedAutomations(member).CountAsync(cancellationToken);

        var sharedReminders = await SharedRemindersAsync(ownerIds, tracked: true, cancellationToken);

        var forgotten = 0;

        if (automations.Count + runs.Count + occurrences.Count + reminders.Count + savedSearches.Count
            + matches.Count + sharedReminders.Count > 0)
        {
            var now = _clock.UtcNow;

            // One phase. Nothing staged here raises an event: the deletes are tracked removes, and the
            // shared reminders change through their own method, which records nothing outside its row.
            await _dbContext.SaveStagedAsync(
                () =>
                {
                    _dbContext.Set<SavedSearchMatch>().RemoveRange(matches);
                    _dbContext.Set<SavedSearch>().RemoveRange(savedSearches);
                    _dbContext.Set<AutomationReminder>().RemoveRange(reminders);
                    _dbContext.Set<AutomationOccurrence>().RemoveRange(occurrences);
                    _dbContext.Set<AutomationRun>().RemoveRange(runs);
                    _dbContext.Set<AutomationDefinition>().RemoveRange(automations);

                    forgotten = sharedReminders.Count(horizon =>
                        horizon.ForgetOwners(ownerIds, AutomationPrivacy.NobodyLeftReason, now));

                    return Task.CompletedTask;
                },
                cancellationToken);
        }

        return Results(
            automations.Count, runs.Count, occurrences.Count, reminders.Count, savedSearches.Count,
            matches.Count, shared, forgotten);
    }

    /// <summary>
    /// The member's own automations: in every scope kind but the shared ones, owned under the member's
    /// identifier — or created by them, which is how a creator automation owned by the creator record's
    /// identifier is found. Only a scope's owner can write into a member's own scope.
    /// </summary>
    private IQueryable<AutomationDefinition> OwnAutomations(Guid userId)
    {
        var member = UserId.From(userId);

        return _dbContext.Set<AutomationDefinition>().IgnoreQueryFilters()
            .Where(row =>
                row.OwnerKind != AutomationOwnerKind.Community &&
                row.OwnerKind != AutomationOwnerKind.Organization &&
                row.OwnerKind != AutomationOwnerKind.Platform &&
                (row.OwnerId == userId || row.CreatedByUserId == member));
    }

    /// <summary>
    /// Every identifier the member's automations were owned under, the member's own always among them,
    /// so runs and occurrences of an automation they deleted earlier are found as well.
    /// </summary>
    private static List<Guid> OwnerIds(Guid userId, IEnumerable<Guid> owners) =>
        [.. owners.Append(userId).Distinct()];

    private IQueryable<AutomationRun> Runs(List<Guid> ownerIds, List<AutomationId> automationIds) =>
        _dbContext.Set<AutomationRun>().IgnoreQueryFilters()
            .Where(row => ownerIds.Contains(row.OwnerId) || automationIds.Contains(row.AutomationId));

    private IQueryable<AutomationOccurrence> Occurrences(List<Guid> ownerIds, List<AutomationId> automationIds) =>
        _dbContext.Set<AutomationOccurrence>().IgnoreQueryFilters()
            .Where(row => ownerIds.Contains(row.OwnerId) || automationIds.Contains(row.AutomationId));

    private IQueryable<AutomationReminder> Reminders(UserId member) =>
        _dbContext.Set<AutomationReminder>().IgnoreQueryFilters()
            .Where(row => row.MemberId == member);

    private IQueryable<SavedSearch> SavedSearches(UserId member) =>
        _dbContext.Set<SavedSearch>().IgnoreQueryFilters()
            .Where(row => row.MemberId == member);

    /// <summary>What was found for the member, by a search they saved or by an automation of theirs.</summary>
    private IQueryable<SavedSearchMatch> Matches(
        List<SavedSearchId> savedSearchIds, List<AutomationId> automationIds)
    {
        List<SavedSearchId> finderIds = [.. savedSearchIds, .. automationIds.Select(SavedSearchMatch.FinderId)];

        return _dbContext.Set<SavedSearchMatch>().IgnoreQueryFilters()
            .Where(row => finderIds.Contains(row.SavedSearchId));
    }

    /// <summary>
    /// The automations a community, an organisation or the platform owns that the member created or
    /// changed, or that run as them. Nothing in them is changed, so every run finds the same ones and
    /// reports them kept.
    /// </summary>
    private IQueryable<AutomationDefinition> SharedAutomations(UserId member) =>
        _dbContext.Set<AutomationDefinition>().IgnoreQueryFilters()
            .Where(row =>
                (row.OwnerKind == AutomationOwnerKind.Community ||
                 row.OwnerKind == AutomationOwnerKind.Organization ||
                 row.OwnerKind == AutomationOwnerKind.Platform) &&
                (row.CreatedByUserId == member || row.RunsAsUserId == member ||
                 row.Audit.Any(entry => entry.ActorUserId == member)));

    /// <summary>
    /// The shared reminders naming any of the member's owner identifiers. The list is stored as text,
    /// so it is narrowed by text first and then read back as identifiers, which is what decides.
    /// </summary>
    private async Task<List<AutomationSubjectHorizon>> SharedRemindersAsync(
        List<Guid> ownerIds, bool tracked, CancellationToken cancellationToken)
    {
        var found = new Dictionary<AutomationSubjectHorizonId, AutomationSubjectHorizon>();

        foreach (var ownerId in ownerIds)
        {
            var text = ownerId.ToString("D");

            var query = _dbContext.Set<AutomationSubjectHorizon>().IgnoreQueryFilters()
                .Where(row => row.ConcernedOwnerIds.Contains(text));

            var candidates = await (tracked ? query : query.AsNoTracking()).ToListAsync(cancellationToken);

            foreach (var horizon in candidates.Where(row => row.Owners().Any(ownerIds.Contains)))
            {
                found.TryAdd(horizon.Id, horizon);
            }
        }

        return [.. found.Values];
    }

    private static ErasureResult[] Results(
        int automations,
        int runs,
        int occurrences,
        int reminders,
        int savedSearches,
        int matches,
        int shared,
        int sharedReminders) =>
    [
        Deleted(AutomationPrivacy.AutomationsDataSet, automations),
        Deleted(AutomationPrivacy.RunsDataSet, runs),
        Deleted(AutomationPrivacy.OccurrencesDataSet, occurrences),
        Deleted(AutomationPrivacy.RemindersDataSet, reminders),
        Deleted(AutomationPrivacy.SavedSearchesDataSet, savedSearches),
        Deleted(AutomationPrivacy.SavedSearchMatchesDataSet, matches),
        shared == 0
            ? new ErasureResult(AutomationPrivacy.Module, AutomationPrivacy.SharedAutomationsDataSet,
                ErasureOutcome.NothingHeld, 0)
            : new ErasureResult(AutomationPrivacy.Module, AutomationPrivacy.SharedAutomationsDataSet,
                ErasureOutcome.Retained, shared, AutomationPrivacy.SharedAutomationsReason),
        new(AutomationPrivacy.Module, AutomationPrivacy.SharedRemindersDataSet,
            sharedReminders == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Anonymized, sharedReminders),
    ];

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(AutomationPrivacy.Module, dataSet,
            count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);
}

/// <summary>
/// Gives a member back their automations and what they did — 21 Dec 2026.
/// <para>
/// Each automation as the member built it — the trigger, the conditions, the actions, the scope and the
/// schedule — with its history; each run with its trigger summary and what every condition and action
/// came to; their reminders; their saved searches with the matches found. And the changes they made to
/// automations a community or organisation owns: what they did and when, not the community's rule.
/// Scheduling internals — the occurrences, the shared reminders — are the platform's bookkeeping, not
/// something the member set or was shown, and are not in the file.
/// </para>
/// </summary>
public sealed class AutomationDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public AutomationDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        _dbContext = dbContext;
    }

    public string Module => AutomationPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var automations = await _dbContext.Set<AutomationDefinition>().IgnoreQueryFilters()
            .AsNoTracking()
            .Include(row => row.Conditions)
            .Include(row => row.Actions)
            .Include(row => row.Audit)
            .AsSplitQuery()
            .Where(row =>
                row.OwnerKind != AutomationOwnerKind.Community &&
                row.OwnerKind != AutomationOwnerKind.Organization &&
                row.OwnerKind != AutomationOwnerKind.Platform &&
                (row.OwnerId == userId || row.CreatedByUserId == member))
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        var automationIds = automations.Select(row => row.Id).ToList();
        var ownerIds = automations.Select(row => row.OwnerId).Append(userId).Distinct().ToList();

        var runs = await _dbContext.Set<AutomationRun>().IgnoreQueryFilters()
            .AsNoTracking()
            .Include(row => row.ConditionOutcomes)
            .Include(row => row.ActionOutcomes)
            .AsSplitQuery()
            .Where(row => ownerIds.Contains(row.OwnerId) || automationIds.Contains(row.AutomationId))
            .OrderBy(row => row.StartedAt)
            .ToListAsync(cancellationToken);

        var reminders = await _dbContext.Set<AutomationReminder>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.MemberId == member)
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        var savedSearches = await _dbContext.Set<SavedSearch>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.MemberId == member)
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        List<SavedSearchId> finderIds =
            [.. savedSearches.Select(row => row.Id), .. automationIds.Select(SavedSearchMatch.FinderId)];

        var matches = await _dbContext.Set<SavedSearchMatch>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => finderIds.Contains(row.SavedSearchId))
            .OrderBy(row => row.MatchedAt)
            .ToListAsync(cancellationToken);

        var shared = await _dbContext.Set<AutomationDefinition>().IgnoreQueryFilters()
            .AsNoTracking()
            .Include(row => row.Audit)
            .Where(row =>
                (row.OwnerKind == AutomationOwnerKind.Community ||
                 row.OwnerKind == AutomationOwnerKind.Organization ||
                 row.OwnerKind == AutomationOwnerKind.Platform) &&
                row.Audit.Any(entry => entry.ActorUserId == member))
            .ToListAsync(cancellationToken);

        var matchesByFinder = matches.ToLookup(row => row.SavedSearchId);

        return
        [
            Section(AutomationPrivacy.AutomationsDataSet,
                automations.Select(automation => AutomationRecord(
                    automation, matchesByFinder[SavedSearchMatch.FinderId(automation.Id)]))),
            Section(AutomationPrivacy.RunsDataSet, runs.Select(RunRecord)),
            Section(AutomationPrivacy.RemindersDataSet, reminders.Select(ReminderRecord)),
            Section(AutomationPrivacy.SavedSearchesDataSet,
                savedSearches.Select(search => SavedSearchRecord(search, matchesByFinder[search.Id]))),
            Section(AutomationPrivacy.SharedChangesDataSet,
                shared
                    .SelectMany(automation => automation.Audit
                        .Where(entry => entry.ActorUserId == member)
                        .Select(entry => SharedChangeRecord(automation, entry)))
                    .OrderBy(record => (DateTimeOffset)record["at"]!)),
        ];
    }

    private static Dictionary<string, object?> AutomationRecord(
        AutomationDefinition automation, IEnumerable<SavedSearchMatch> matches) =>
        new(StringComparer.Ordinal)
        {
            ["name"] = automation.Name,
            ["description"] = automation.Description,
            ["status"] = automation.Status.ToString(),
            ["trigger"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["key"] = automation.TriggerKey,
                ["parameters"] = automation.TriggerParameters,
            },
            ["conditions"] = automation.Conditions
                .OrderBy(condition => condition.Position)
                .Select(condition => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["key"] = condition.Key,
                    ["operator"] = condition.Operator,
                    ["value"] = condition.Value,
                    ["secondaryValue"] = condition.SecondaryValue,
                })
                .ToList(),
            ["actions"] = automation.Actions
                .OrderBy(action => action.Position)
                .Select(action => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["key"] = action.Key,
                    ["parameters"] = action.Parameters,
                })
                .ToList(),
            ["scope"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["ownerKind"] = automation.OwnerKind.ToString(),
                ["communityIds"] = automation.CommunityIdList().ToList(),
                ["isCrossCommunity"] = automation.IsCrossCommunity,
                ["countryCodes"] = automation.CountryCodeList().ToList(),
                ["neighbourhoodIds"] = automation.NeighbourhoodIdList().ToList(),
            },
            ["schedule"] = automation.HasSchedule
                ? new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["frequency"] = automation.Frequency.ToString(),
                    ["timezoneMode"] = automation.TimezoneMode.ToString(),
                    ["timeZoneId"] = automation.TimeZoneId,
                    ["hour"] = automation.Hour,
                    ["minute"] = automation.Minute,
                    ["daysOfWeek"] = automation.DayOfWeekList().ToList(),
                    ["dayOfMonth"] = automation.DayOfMonth,
                    ["startsAt"] = automation.StartsAt,
                    ["endsAt"] = automation.EndsAt,
                    ["maxExecutions"] = automation.MaxExecutions,
                    ["eventOffsetMinutes"] = automation.EventOffsetMinutes,
                    ["eventOffsetAnchor"] = automation.EventOffsetAnchor,
                    ["description"] = automation.CustomDescription,
                }
                : null,
            ["createdAt"] = automation.CreatedAt,
            ["updatedAt"] = automation.UpdatedAt,
            ["lastRunAt"] = automation.LastRunAt,
            ["executionCount"] = automation.ExecutionCount,
            ["history"] = automation.Audit
                .OrderBy(entry => entry.At)
                .Select(entry => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["action"] = entry.Action.ToString(),
                    ["by"] = entry.ActorLabel,
                    ["at"] = entry.At,
                    ["detail"] = entry.Detail,
                })
                .ToList(),
            ["matches"] = MatchRecords(matches),
        };

    private static Dictionary<string, object?> RunRecord(AutomationRun run) =>
        new(StringComparer.Ordinal)
        {
            ["automationName"] = run.AutomationName,
            ["status"] = run.Status.ToString(),
            ["reason"] = run.Reason.ToString(),
            ["triggerKey"] = run.TriggerKey,
            ["triggerSummary"] = run.TriggerSummary,
            ["triggeredAt"] = run.TriggeredAt,
            ["startedAt"] = run.StartedAt,
            ["completedAt"] = run.CompletedAt,
            ["failureMessage"] = run.FailureMessage,
            ["isSimulated"] = run.IsSimulated,
            ["conditions"] = run.ConditionOutcomes
                .Select(outcome => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["condition"] = outcome.Label,
                    ["matched"] = outcome.Matched,
                    ["explanation"] = outcome.Explanation,
                })
                .ToList(),
            ["actions"] = run.ActionOutcomes
                .Select(outcome => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["action"] = outcome.ActionKey,
                    ["label"] = outcome.Label,
                    ["status"] = outcome.Status.ToString(),
                    ["suppressionReason"] = outcome.SuppressionReason,
                    ["message"] = outcome.Message,
                    ["completedAt"] = outcome.CompletedAt,
                })
                .ToList(),
        };

    private static Dictionary<string, object?> ReminderRecord(AutomationReminder reminder) =>
        new(StringComparer.Ordinal)
        {
            ["subjectKind"] = reminder.SubjectKind,
            ["subjectId"] = reminder.SubjectId,
            ["subjectTitle"] = reminder.SubjectTitle,
            ["subjectMoment"] = reminder.SubjectMoment,
            ["offsetMinutes"] = reminder.OffsetMinutes,
            ["anchor"] = reminder.Anchor,
            ["timeZoneId"] = reminder.TimeZoneId,
            ["state"] = reminder.State.ToString(),
            ["scheduledFor"] = reminder.ScheduledFor,
            ["sentAt"] = reminder.SentAt,
            ["createdAt"] = reminder.CreatedAt,
        };

    private static Dictionary<string, object?> SavedSearchRecord(
        SavedSearch search, IEnumerable<SavedSearchMatch> matches) =>
        new(StringComparer.Ordinal)
        {
            ["subject"] = search.Subject.ToString(),
            ["name"] = search.Name,
            ["criteria"] = search.Criteria,
            ["querySummary"] = search.QuerySummary,
            ["alertsEnabled"] = search.AlertsEnabled,
            ["alertFrequency"] = search.AlertFrequency.ToString(),
            ["watchFor"] = search.WatchForList().ToList(),
            ["createdAt"] = search.CreatedAt,
            ["updatedAt"] = search.UpdatedAt,
            ["lastMatchedAt"] = search.LastMatchedAt,
            ["matches"] = MatchRecords(matches),
        };

    private static List<Dictionary<string, object?>> MatchRecords(IEnumerable<SavedSearchMatch> matches) =>
        [.. matches
            .Select(match => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["matchedItemId"] = match.MatchedItemId,
                ["change"] = match.Change,
                ["matchedAt"] = match.MatchedAt,
                ["notified"] = match.Notified,
            })];

    private static Dictionary<string, object?> SharedChangeRecord(
        AutomationDefinition automation, AutomationAuditRecord entry) =>
        new(StringComparer.Ordinal)
        {
            ["automationName"] = automation.Name,
            ["ownerKind"] = automation.OwnerKind.ToString(),
            ["action"] = entry.Action.ToString(),
            ["at"] = entry.At,
            ["detail"] = entry.Detail,
        };

    private static ExportSection Section(
        string dataSet, IEnumerable<Dictionary<string, object?>> records) =>
        new(AutomationPrivacy.Module, dataSet, [.. records]);
}
