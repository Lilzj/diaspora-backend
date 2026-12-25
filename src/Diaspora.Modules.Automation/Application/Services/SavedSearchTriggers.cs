using Diaspora.Contracts.Events;
using Diaspora.Modules.Automation.Application.Engine;
using Diaspora.Modules.Automation.Application.Mapping;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Catalog;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Domain.Runs;
using Diaspora.Modules.Automation.Domain.SavedSearches;
using Diaspora.Modules.Automation.Observability;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Automation.Application.Services;

/// <summary>
/// What follows when an item comes up that people can find, or is gone: the saved searches it fits, and the
/// automations on <c>savedSearch.newMatch</c> and <c>savedSearch.availabilityChanged</c>.
/// <para>
/// Nothing fired those two until 24 Dec 2026. A member who asked to hear of a new home or a new job heard nothing.
/// </para>
/// <para>
/// <b>An automation that says what to look for is a search by itself.</b> Its trigger names a subject, and its
/// conditions are the search. One that names none runs on what the searches its owner saved find.
/// </para>
/// <para>
/// <b>Each automation has an item once, ever</b>, as a saved search does. And whatever several of a member's searches
/// and automations find is one message to them, because the item is the news.
/// </para>
/// </summary>
public sealed class SavedSearchTriggers
{
    private const string NewMatch = "savedSearch.newMatch";
    private const string NoLongerAvailable = "savedSearch.availabilityChanged";

    /// <summary>How many automations are read at a time.</summary>
    private const int PageSize = 500;

    /// <summary>
    /// The conditions that say what to look for. An item that does not meet one is not what they asked for, and
    /// their history says nothing of it: it would list every home on the platform. Any other condition is left to
    /// the engine, whose run says what held it back.
    /// </summary>
    private static readonly string[] WhatToLookFor =
        ["country", "category", "neighbourhood", "priceBelow", "priceAbove"];

    private readonly SavedSearchMatcher _matcher;
    private readonly AutomationEngine _engine;
    private readonly IAutomationRepository _automations;
    private readonly ISavedSearchRepository _searches;
    private readonly IClock _clock;

    public SavedSearchTriggers(
        SavedSearchMatcher matcher,
        AutomationEngine engine,
        IAutomationRepository automations,
        ISavedSearchRepository searches,
        IClock clock)
    {
        _matcher = matcher;
        _engine = engine;
        _automations = automations;
        _searches = searches;
        _clock = clock;
    }

    /// <param name="subject">What kind of item it is.</param>
    /// <param name="item">The item.</param>
    /// <param name="change"><c>newMatch</c> when it came up, <c>availabilityChange</c> when it is gone.</param>
    /// <param name="fact">What its module published about it.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public Task ObserveAsync(
        SavedSearchSubject subject,
        SavedSearchCandidate item,
        string change,
        IIntegrationEvent fact,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fact);

        return string.Equals(change, SavedSearchMatch.Found, StringComparison.Ordinal)
            ? FoundAsync(subject, item, fact, cancellationToken)
            : GoneAsync(subject, item, fact, cancellationToken);
    }

    /// <summary>
    /// The searches are looked up first and speak last. The automations need to know what they found, and what they
    /// are going to say.
    /// </summary>
    private async Task FoundAsync(
        SavedSearchSubject subject,
        SavedSearchCandidate item,
        IIntegrationEvent fact,
        CancellationToken cancellationToken)
    {
        var searches = await _matcher.FindAsync(subject, item, cancellationToken);
        var told = WhoHears(searches, SavedSearchMatch.Found);

        var automations = (await _automations.ListWatchesAsync(NewMatch, cancellationToken))
            .Where(automation => SubjectOf(automation.TriggerParameters) is { } named
                ? IsThis(subject, named)
                : told.ContainsKey(automation.OwnerId))
            .ToList();

        var reached = await RunAsync(
            automations,
            ContextOf(NewMatch, subject, item, fact),
            item.ItemId,
            SavedSearchMatch.Found,
            told,
            cancellationToken);

        await _matcher.RecordAsync(subject, item, searches, reached, cancellationToken);
    }

    /// <summary>Only for those it was once found for. Nobody else has heard of it.</summary>
    private async Task GoneAsync(
        SavedSearchSubject subject,
        SavedSearchCandidate item,
        IIntegrationEvent fact,
        CancellationToken cancellationToken)
    {
        var findings = await _matcher.ListGoneAsync(subject, item, cancellationToken);

        var automations = (await _automations.ListWatchesAsync(NoLongerAvailable, cancellationToken))
            .Where(automation =>
                SubjectOf(automation.TriggerParameters) is not { } named || IsThis(subject, named))
            .ToList();

        var foundFor = await _searches.ListFoundForAsync(
            item.ItemId,
            [.. automations.Select(automation => automation.OwnerId).Distinct()],
            NewMatch,
            cancellationToken);

        var reached = await RunAsync(
            [.. automations.Where(automation => foundFor.Contains(automation.OwnerId))],
            ContextOf(NoLongerAvailable, subject, item, fact),
            item.ItemId,
            SavedSearchMatch.Gone,
            WhoHears(findings.Select(finding => finding.Search), SavedSearchMatch.Gone),
            cancellationToken);

        await _matcher.RecordGoneAsync(subject, item, findings, reached, cancellationToken);
    }

    /// <summary>Whose searches these are, and how those that watch for this change will tell them of it.</summary>
    private static Dictionary<Guid, AutomationChannels> WhoHears(IEnumerable<SavedSearch> searches, string change) =>
        searches
            .GroupBy(search => search.MemberId.Value)
            .ToDictionary(
                member => member.Key,
                member => member
                    .Where(search => search.Watches(change))
                    .Aggregate(
                        AutomationChannels.None,
                        (channels, search) => channels | ChannelsOf(search.AlertFrequency)));

    /// <summary>Runs those that the item fits and that have not had it.</summary>
    /// <returns>The members they told.</returns>
    private async Task<IReadOnlySet<Guid>> RunAsync(
        IReadOnlyCollection<AutomationWatch> automations,
        AutomationTriggerContext context,
        Guid itemId,
        string change,
        Dictionary<Guid, AutomationChannels> told,
        CancellationToken cancellationToken)
    {
        AutomationTelemetry.TriggerObserved(context.TriggerKey);

        var reached = new HashSet<Guid>();
        var fitting = await ListFittingAsync(automations, context, itemId, cancellationToken);

        if (fitting.Count == 0)
        {
            return reached;
        }

        AutomationTelemetry.Triggered.Add(
            1, new KeyValuePair<string, object?>("trigger", context.TriggerKey));

        // A push or an email fills the inbox as well, so those that send one go before those that only do that.
        foreach (var automation in fitting
                     .OrderBy(FillsOnlyTheInbox)
                     .ThenBy(automation => automation.CreatedAt)
                     .ThenBy(automation => automation.Id.Value))
        {
            var owner = automation.OwnerId;

            var run = await _engine.RunOneAsync(
                automation,
                context with { ConcernedOwnerIds = [owner], AlreadyTold = told.GetValueOrDefault(owner) },
                AutomationRunReason.DomainEvent,
                isSimulated: false,
                cancellationToken);

            if (run is null or { Status: AutomationRunStatus.Skipped or AutomationRunStatus.Failed })
            {
                // It did nothing: something else its owner asked for held it back, or it was refused. They have
                // not heard, and will if the item comes back on offer.
                continue;
            }

            var match = SavedSearchMatch.Record(
                SavedSearchMatch.FinderId(automation.Id), itemId, change, _clock.UtcNow);

            _searches.AddMatch(match);

            if (ChannelsOf(run) is var said and not AutomationChannels.None)
            {
                match.MarkNotified();
                reached.Add(owner);
                told[owner] = told.GetValueOrDefault(owner) | said;
            }
        }

        await _searches.SaveChangesAsync(cancellationToken);

        return reached;
    }

    private async Task<List<AutomationDefinition>> ListFittingAsync(
        IReadOnlyCollection<AutomationWatch> automations,
        AutomationTriggerContext context,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        var hadIt = (await _searches.ListMatchesAsync(
                [.. automations.Select(automation => SavedSearchMatch.FinderId(automation.Id))],
                itemId,
                cancellationToken))
            .Select(match => match.SavedSearchId)
            .ToHashSet();

        var fitting = new List<AutomationDefinition>();

        foreach (var page in automations
                     .Select(automation => automation.Id)
                     .Where(id => !hadIt.Contains(SavedSearchMatch.FinderId(id)))
                     .Chunk(PageSize))
        {
            var rules = await _automations.ListWithRulesAsync(page, cancellationToken);

            fitting.AddRange(rules.Where(rule => Fits(rule, context)));
        }

        return fitting;
    }

    private static bool Fits(AutomationDefinition automation, AutomationTriggerContext context) =>
        AutomationConditionEvaluator
            .EvaluateAll(
                automation.Conditions.Where(condition => WhatToLookFor.Contains(condition.Key)), context)
            .All(entry => entry.Verdict.Matched);

    private static AutomationTriggerContext ContextOf(
        string triggerKey, SavedSearchSubject subject, SavedSearchCandidate item, IIntegrationEvent fact) =>
        new()
        {
            TriggerKey = triggerKey,
            TriggerEventId = $"{fact.EventId:N}:{triggerKey}",
            ConcernedOwnerIds = [],
            SubjectType = KindOf(subject),
            SubjectId = item.ItemId,
            SubjectTitle = item.Title,
            Summary = item.Summary,
            OccurredAt = fact.OccurredAt,
            IsSearchResult = true,
            Values = ValuesOf(item)
        };

    /// <summary>
    /// What the item says about each condition. One it says nothing about is left out, and is then not met: a home
    /// whose rent is not shown is not below anybody's limit.
    /// </summary>
    private static Dictionary<string, string?> ValuesOf(SavedSearchCandidate item)
    {
        var values = AutomationTriggerContext.NewValues();

        Take("country", "country");
        Take("category", "category");
        Take("category", "accommodationType");
        Take("neighbourhood", "neighbourhood");
        Take("priceBelow", "price");
        Take("priceAbove", "price");

        return values;

        void Take(string condition, string field)
        {
            if (item.Fields.TryGetValue(field, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                values[condition] = value;
            }
        }
    }

    /// <summary>
    /// What a trigger's parameters say to look for, or null when they leave it to the searches the owner saved.
    /// </summary>
    public static string? SubjectOf(string? triggerParameters) =>
        AutomationMapper.ReadParameters(triggerParameters ?? string.Empty).TryGetValue("subject", out var subject)
        && !string.IsNullOrWhiteSpace(subject)
            ? subject.Trim()
            : null;

    private static bool IsThis(SavedSearchSubject subject, string named) =>
        string.Equals(subject.ToString(), named, StringComparison.OrdinalIgnoreCase);

    private static string KindOf(SavedSearchSubject subject) => subject switch
    {
        SavedSearchSubject.Jobs => AutomationSubjectKinds.Job,
        SavedSearchSubject.Marketplace => AutomationSubjectKinds.Listing,
        SavedSearchSubject.Housing => AutomationSubjectKinds.Housing,
        SavedSearchSubject.Providers => AutomationSubjectKinds.Provider,
        SavedSearchSubject.Events => AutomationSubjectKinds.Event,
        _ => AutomationSubjectKinds.Generic
    };

    private static bool FillsOnlyTheInbox(AutomationDefinition automation) =>
        automation.Actions.All(action =>
            AutomationActionDispatcher.ChannelsOf(action.Key)
                is AutomationChannels.None or AutomationChannels.Inbox);

    /// <summary>How a run told its owner, if it did.</summary>
    private static AutomationChannels ChannelsOf(AutomationRun run) =>
        run.ActionOutcomes
            .Where(outcome => outcome.Status
                is AutomationActionOutcomeStatus.Pending or AutomationActionOutcomeStatus.Succeeded)
            .Aggregate(
                AutomationChannels.None,
                (channels, outcome) => channels | AutomationActionDispatcher.ChannelsOf(outcome.ActionKey));

    /// <summary>
    /// How a saved search tells its member. A daily one is in the inbox at once, and waits for the push of the day.
    /// </summary>
    private static AutomationChannels ChannelsOf(SavedSearchAlertFrequency frequency) => frequency switch
    {
        SavedSearchAlertFrequency.Off => AutomationChannels.None,
        SavedSearchAlertFrequency.Instant => AutomationChannels.Inbox | AutomationChannels.Push,
        _ => AutomationChannels.Inbox
    };
}
