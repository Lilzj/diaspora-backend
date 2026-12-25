using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Automation.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Automation.Application.Services;
using Diaspora.Modules.Automation.Catalog;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Domain.SavedSearches;
using Diaspora.Modules.Notifications.Application.Consumers.Automation;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Extensibility.Routing;
using Diaspora.Platform.Messaging;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Automation;

/// <summary>
/// What a saved search asks to have sent, and what tells one alert from another — 22 Dec 2026. Every
/// alert named an empty run and an empty action, so all of a member's alerts were one message, and a
/// match within half an hour of another was dropped as a repeat of it.
/// </summary>
public sealed class SavedSearchAlertTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 19, 0, 0, TimeSpan.Zero);

    private readonly ISavedSearchRepository _searches = Substitute.For<ISavedSearchRepository>();
    private readonly IIntegrationEventPublisher _publisher = Substitute.For<IIntegrationEventPublisher>();
    private readonly List<SavedSearchMatch> _recorded = [];
    private readonly List<IIntegrationEvent> _published = [];

    public SavedSearchAlertTests()
    {
        _searches.AddMatch(Arg.Do<SavedSearchMatch>(_recorded.Add));
        _publisher.PublishAsync(Arg.Do<IIntegrationEvent>(_published.Add), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Each_item_found_is_asked_for_under_its_own_id()
    {
        Watching(Search("Bicycles"));

        var road = await PublishItemAsync("Road bike");
        var child = await PublishItemAsync("Child's bicycle");

        Requested.Select(request => request.ActionId).Should().Equal(road, child);
    }

    /// <summary>
    /// Through the consumer, because the defect sat between two modules that were each right: this one
    /// chooses the identity and the notification module compares it. A message with a group key is not
    /// compared at all, so an alert must not have one.
    /// </summary>
    [Fact]
    public async Task Two_items_are_two_messages_and_one_delivered_twice_is_one()
    {
        Watching(Search("Bicycles"));

        await PublishItemAsync("Road bike");
        await PublishItemAsync("Child's bicycle");

        var road = await DeliverAsync(Requested[0]);
        var roadAgain = await DeliverAsync(Requested[0]);
        var child = await DeliverAsync(Requested[1]);

        child.SubjectId.Should().NotBe(road.SubjectId, "another listing is another message");
        roadAgain.SubjectId.Should().Be(road.SubjectId, "the same one delivered twice is still one");

        new[] { road, roadAgain, child }.Should().OnlyContain(trigger => trigger.GroupKey == null);
    }

    /// <summary>
    /// The listing is the news, so a member hears about it once however many of their searches find it.
    /// Each search records the match for itself.
    /// </summary>
    [Fact]
    public async Task One_item_that_two_searches_find_is_one_message_and_a_match_for_each()
    {
        var member = UserId.New();
        var bicycles = Search("Bicycles", member);
        var anything = Search("Anything in Rose Hill", member);
        Watching(bicycles, anything);

        await PublishItemAsync("Road bike");

        _recorded.Select(match => match.SavedSearchId).Should().Equal(bicycles.Id, anything.Id);

        var first = await DeliverAsync(Requested[0]);
        var second = await DeliverAsync(Requested[1]);

        second.RecipientUserId.Should().Be(first.RecipientUserId);
        second.SubjectId.Should().Be(first.SubjectId);
    }

    /// <summary>
    /// The id is an item's and not an action's, so nothing may be told to settle an action by it.
    /// </summary>
    [Fact]
    public async Task An_alert_names_no_run_and_no_receipt_is_sent_for_it()
    {
        Watching(Search("Bicycles"));

        await PublishItemAsync("Road bike");

        var request = Requested.Should().ContainSingle().Subject;
        request.RunId.Should().Be(Guid.Empty);
        request.RequiresSettlementReceipt.Should().BeFalse();

        await DeliverAsync(request);

        _published.Should().ContainSingle("a receipt would be a second event").Which.Should().BeSameAs(request);
    }

    /// <summary>The member's data export repeats this, and used to say that nothing was ever announced.</summary>
    [Theory]
    [InlineData(SavedSearchAlertFrequency.Instant, true)]
    [InlineData(SavedSearchAlertFrequency.Off, false)]
    public async Task A_match_records_whether_an_alert_was_asked_for(
        SavedSearchAlertFrequency frequency, bool announced)
    {
        Watching(Search("Bicycles", frequency: frequency));

        await PublishItemAsync("Road bike");

        Requested.Should().HaveCount(announced ? 1 : 0);
        _recorded.Should().ContainSingle().Which.Notified.Should().Be(announced);
    }

    /// <summary>
    /// The audience picks the rule, and the rule says whether the push goes out now or waits for the
    /// member's daily one. The app saves every search as "instant", and that choice went no further.
    /// </summary>
    [Theory]
    [InlineData(SavedSearchAlertFrequency.Instant, "saved-search-instant")]
    [InlineData(SavedSearchAlertFrequency.Daily, "saved-search")]
    [InlineData(SavedSearchAlertFrequency.Weekly, "saved-search")]
    public async Task How_soon_the_member_wants_to_hear_picks_the_rule(
        SavedSearchAlertFrequency frequency, string audience)
    {
        Watching(Search("Bicycles", frequency: frequency));

        await PublishItemAsync("Road bike");

        Requested.Should().ContainSingle().Which.Audience.Should().Be(audience);
    }

    /// <summary>
    /// A search is pushed once an hour at most, so the limit has to know one from another. The member chose
    /// how soon they hear about it, and a digest setting for the whole category must not undo that.
    /// </summary>
    [Fact]
    public async Task Everything_one_search_finds_is_one_stream()
    {
        var bicycles = Search("Bicycles");
        var anything = Search("Anything in Rose Hill");
        Watching(bicycles, anything);

        await PublishItemAsync("Road bike");
        await PublishItemAsync("Child's bicycle");

        var streams = new List<NotificationStream?>();

        foreach (var request in Requested)
        {
            streams.Add((await DeliverAsync(request)).Stream);
        }

        var first = new NotificationStream($"saved-search:{bicycles.Id.Value:N}", HasOwnTiming: true);
        var second = new NotificationStream($"saved-search:{anything.Id.Value:N}", HasOwnTiming: true);
        streams.Should().Equal(first, second, first, second);
    }

    /// <summary>
    /// Something can go within half an hour of coming up, and a message is a repeat of another with the same template
    /// about the same item. So "gone" has rules and a template of its own, and counts towards the search's one push an
    /// hour all the same (25 Dec 2026).
    /// </summary>
    [Theory]
    [InlineData(SavedSearchAlertFrequency.Instant, DeliveryPolicy.Immediate)]
    [InlineData(SavedSearchAlertFrequency.Daily, DeliveryPolicy.Digest)]
    [InlineData(SavedSearchAlertFrequency.Weekly, DeliveryPolicy.Digest)]
    public async Task Something_that_is_gone_has_words_of_its_own_and_the_same_stream(
        SavedSearchAlertFrequency frequency, DeliveryPolicy timing)
    {
        var search = Search("Bicycles", frequency: frequency, watchFor: ["newMatch", "availabilityChange"]);
        Watching(search);

        var road = await PublishItemAsync("Road bike");
        _searches.ListMatchesAsync(
                Arg.Is<IReadOnlyCollection<SavedSearchId>>(ids => ids.Contains(search.Id)),
                road,
                Arg.Any<CancellationToken>())
            .Returns(_recorded);
        await TakeAwayAsync(road, "Road bike");
        await TakeAwayAsync(road, "Road bike");

        var templates = Requested.Select(request => RuleFor(request.Audience).TemplateKey).ToList();
        templates.Should().Equal("automation.saved-search", "automation.saved-search.gone");
        RuleFor(Requested[1].Audience).Policy.Should().Be(timing);

        (await DeliverAsync(Requested[1])).Stream.Should().Be((await DeliverAsync(Requested[0])).Stream);
        _recorded.Should().ContainSingle().Which.Change.Should().Be(SavedSearchMatch.Gone);
    }

    private static NotificationRuleSeed RuleFor(string audience) =>
        new AutomationNotificationRuleContributor().GetRules()
            .Should().ContainSingle(rule => rule.Audience == audience).Subject;

    /// <summary>
    /// An automation that looks for something can find as many in an hour, so what it finds is one stream too
    /// (24 Dec 2026). The member said what it does and not how soon, so their digest setting still counts.
    /// </summary>
    [Fact]
    public async Task Everything_one_automation_looked_for_is_one_stream_and_what_else_it_says_is_not()
    {
        var found = new AutomationDeliveryRequestedIntegrationEvent
        {
            AutomationId = Guid.NewGuid(),
            RunId = Guid.NewGuid(),
            ActionId = Guid.NewGuid(),
            RecipientUserId = Guid.NewGuid(),
            Audience = AutomationNotificationKeys.OwnerPushAudience,
            AutomationName = "Bicycles for me",
            Summary = "Road bike",
            IsSearchResult = true
        };

        (await DeliverAsync(found)).Stream
            .Should().Be(new NotificationStream($"automation:{found.AutomationId:N}"));

        (await DeliverAsync(found with { IsSearchResult = false })).Stream.Should().BeNull();
    }

    private List<AutomationDeliveryRequestedIntegrationEvent> Requested =>
        [.. _published.OfType<AutomationDeliveryRequestedIntegrationEvent>()];

    private void Watching(params SavedSearch[] searches) =>
        _searches.ListWatchingAsync(SavedSearchSubject.Marketplace, Arg.Any<CancellationToken>())
            .Returns(searches);

    /// <summary>One listing going live, as the publication consumer hands it over, and its id.</summary>
    private async Task<Guid> PublishItemAsync(string title)
    {
        var item = new SavedSearchCandidate(
            Guid.NewGuid(), title, new Dictionary<string, string?> { ["category"] = "bicycles" }, null);

        var matcher = Matcher();

        await matcher.RecordAsync(
            SavedSearchSubject.Marketplace,
            item,
            await matcher.FindAsync(SavedSearchSubject.Marketplace, item),
            new HashSet<Guid>());

        return item.ItemId;
    }

    /// <summary>The same listing sold.</summary>
    private async Task TakeAwayAsync(Guid item, string title)
    {
        var matcher = Matcher();
        var sold = new SavedSearchCandidate(item, title, new Dictionary<string, string?>(), null);

        await matcher.RecordGoneAsync(
            SavedSearchSubject.Marketplace,
            sold,
            await matcher.ListGoneAsync(SavedSearchSubject.Marketplace, sold),
            new HashSet<Guid>());
    }

    private SavedSearchMatcher Matcher()
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        return new SavedSearchMatcher(_searches, _publisher, clock, NullLogger<SavedSearchMatcher>.Instance);
    }

    /// <summary>What the notification module asks its dispatcher to send for one request.</summary>
    private async Task<NotificationTrigger> DeliverAsync(AutomationDeliveryRequestedIntegrationEvent request)
    {
        var dispatcher = new RecordingDispatcher();

        await new AutomationNotificationConsumer(dispatcher, _publisher).Handle(
            new IntegrationEventNotification<AutomationDeliveryRequestedIntegrationEvent>(request),
            CancellationToken.None);

        return dispatcher.Triggers.Should().ContainSingle().Subject;
    }

    private static SavedSearch Search(
        string name,
        UserId? member = null,
        SavedSearchAlertFrequency frequency = SavedSearchAlertFrequency.Instant,
        string[]? watchFor = null)
    {
        const string criteria = """{"category":"bicycles"}""";

        return SavedSearch.Create(
            member ?? UserId.New(),
            SavedSearchSubject.Marketplace,
            name,
            criteria,
            SavedSearchMatcher.Fingerprint(criteria),
            name,
            alertsEnabled: true,
            frequency,
            watchFor ?? ["newMatch"],
            Now);
    }

    private sealed class RecordingDispatcher : INotificationDispatcher
    {
        private readonly List<NotificationTrigger> _triggers = [];

        public IReadOnlyList<NotificationTrigger> Triggers => _triggers;

        public Task<Result<NotificationDispatchResult>> DispatchAsync(
            NotificationTrigger trigger, CancellationToken cancellationToken = default)
        {
            _triggers.Add(trigger);

            return Task.FromResult(
                Result.Success(NotificationDispatchResult.Nothing(trigger.RecipientUserId)));
        }

        public Task CallOffAsync(
            UserId recipientUserId,
            string sourceModule,
            string subjectType,
            string subjectId,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
