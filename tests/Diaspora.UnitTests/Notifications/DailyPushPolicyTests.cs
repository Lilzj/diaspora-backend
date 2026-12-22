using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Application.Services;
using Diaspora.Modules.Notifications.Domain.Catalog;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.Identifiers;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Channels;
using Diaspora.Modules.Notifications.Extensibility.Throttling;
using Diaspora.Modules.Notifications.Infrastructure.Channels;
using Diaspora.Modules.Notifications.Infrastructure.Throttling;
using Diaspora.Modules.Notifications.Options;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// Which pushes wait for the member's daily one, and which go out at once — as the owner decided on
/// 22 Dec 2026. One push a day by default, and a saved search at once, but at most once an hour.
/// </summary>
public sealed class DailyPushPolicyTests
{
    private static readonly NotificationStream Search = new("saved-search:1", HasOwnTiming: true);

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 19, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Morning = new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
    private static readonly UserId Member = UserId.New();

    private readonly CountingThrottle _throttle = new();

    [Fact]
    public async Task A_push_whose_rule_asks_for_the_digest_waits_until_the_morning()
    {
        var push = await PushAsync(NewMember(), DeliveryPolicy.Digest);

        push.Outcome.Should().Be(DeliveryStatus.Digested);
        push.DeliverAfter.Should().Be(Morning);
    }

    /// <summary>A member has settings only once they, or their phone, have changed one.</summary>
    [Fact]
    public async Task So_does_one_to_a_member_who_has_saved_no_settings()
    {
        var push = await PushAsync(settings: null, DeliveryPolicy.Digest);

        push.Outcome.Should().Be(DeliveryStatus.Digested);
        push.DeliverAfter.Should().Be(Morning);
    }

    [Fact]
    public async Task So_does_one_in_a_category_the_member_wants_once_a_day()
    {
        (await PushAsync(OnceADay(), DeliveryPolicy.Immediate)).Outcome.Should().Be(DeliveryStatus.Digested);
    }

    [Fact]
    public async Task A_member_who_switched_the_daily_push_off_gets_each_one_at_once()
    {
        var push = await PushAsync(WithoutDigest(), DeliveryPolicy.Digest);

        push.Outcome.Should().Be(DeliveryStatus.Pending);
        push.DeliverAfter.Should().Be(Now);
    }

    /// <summary>
    /// The news that somebody's community is closing was held with the pushes, and an email has no daily one
    /// to wait for. It was never sent.
    /// </summary>
    [Fact]
    public async Task An_email_never_waits()
    {
        var member = NewMember();
        member.SetChannel(NotificationChannelKind.Email, isEnabled: true);
        member.SetCategoryEnabled("communities", isEnabled: true);

        var email = await PlanAsync(NotificationChannelKind.Email, member, DeliveryPolicy.Digest);

        email.Outcome.Should().Be(DeliveryStatus.Pending);
        email.DeliverAfter.Should().Be(Now);
    }

    /// <summary>An event's reminder, held until the next morning, could arrive after the event.</summary>
    [Fact]
    public async Task A_push_with_a_time_of_its_own_never_waits()
    {
        var push = await PushAsync(OnceADay(), DeliveryPolicy.Scheduled, scheduledFor: Now.AddHours(2));

        push.Outcome.Should().Be(DeliveryStatus.Deferred);
        push.DeliverAfter.Should().Be(Now.AddHours(2));
    }

    [Fact]
    public async Task The_first_match_of_a_search_goes_out_at_once_and_the_next_waits_for_the_morning()
    {
        var first = await PushAsync(NewMember(), DeliveryPolicy.Immediate, Search);
        var second = await PushAsync(NewMember(), DeliveryPolicy.Immediate, Search);

        first.Outcome.Should().Be(DeliveryStatus.Pending);
        first.DeliverAfter.Should().Be(Now);
        second.Outcome.Should().Be(DeliveryStatus.Digested);
        second.DeliverAfter.Should().Be(Morning);
    }

    /// <summary>
    /// A search's limit is its own. The match that waits takes nothing from the pushes the member may be
    /// sent in an hour, so a broad search cannot silence a chat.
    /// </summary>
    [Fact]
    public async Task A_match_that_waits_uses_nothing_up()
    {
        await PushAsync(NewMember(), DeliveryPolicy.Immediate, Search);
        await PushAsync(NewMember(), DeliveryPolicy.Immediate, Search);
        await PushAsync(NewMember(), DeliveryPolicy.Immediate, Search with { Key = "saved-search:2" });

        _throttle.Pushes.Should().Be(2);
    }

    /// <summary>The member asked to hear about that one search at once.</summary>
    [Fact]
    public async Task A_category_wanted_once_a_day_does_not_hold_back_a_search_wanted_at_once()
    {
        (await PushAsync(OnceADay(), DeliveryPolicy.Immediate, Search))
            .Outcome.Should().Be(DeliveryStatus.Pending);
    }

    /// <summary>
    /// The limit alone says nothing about what the member wants. An administrator hears about the requests
    /// to join their organisation without having asked to hear of them at once.
    /// </summary>
    [Fact]
    public async Task It_does_hold_back_what_the_member_did_not_choose_the_timing_of()
    {
        var push = await PushAsync(OnceADay(), DeliveryPolicy.Immediate, Search with { HasOwnTiming = false });

        push.Outcome.Should().Be(DeliveryStatus.Digested);
        push.DeliverAfter.Should().Be(Morning);
        _throttle.Streams.Should().BeEmpty("it has not used its push for the hour");
    }

    /// <summary>Only the member can choose this, and then nothing collects what the hour holds back.</summary>
    [Fact]
    public async Task Without_a_daily_push_the_next_match_is_in_the_inbox_only()
    {
        await PushAsync(WithoutDigest(), DeliveryPolicy.Immediate, Search);
        var second = await PushAsync(WithoutDigest(), DeliveryPolicy.Immediate, Search);

        second.Outcome.Should().Be(DeliveryStatus.Suppressed);
        second.ReasonCode.Should().Be(SuppressionReasons.Throttled);
    }

    /// <summary>
    /// Held one by one, ten searches would send ten pushes the minute the member's quiet hours end.
    /// </summary>
    [Fact]
    public async Task A_match_found_while_the_member_sleeps_waits_for_the_morning()
    {
        var member = NewMember();
        member.SetQuietHours(true, 18, 7);

        var match = await PushAsync(member, DeliveryPolicy.Immediate, Search);

        match.Outcome.Should().Be(DeliveryStatus.Digested);
        match.DeliverAfter.Should().Be(Morning);
        _throttle.Streams.Should().BeEmpty("the search has not used its push for the hour");
    }

    /// <summary>One an hour for each member and each search, counted apart from the rest of their pushes.</summary>
    [Fact]
    public async Task The_limit_is_one_an_hour_for_one_members_search()
    {
        var limiter = Substitute.For<ISubjectRateLimiter>();

        await new SubjectRateLimitNotificationThrottle(limiter, Defaults)
            .TryAcquireStreamAsync(Member, NotificationChannelKind.Push, Search.Key);

        await limiter.Received(1).AcquireAsync(
            $"notification-streams:Push:{Member.Value}:{Search.Key}",
            1,
            TimeSpan.FromHours(1),
            Arg.Any<CancellationToken>());
    }

    private static IOptions<NotificationOptions> Defaults => Options.Create(new NotificationOptions());

    private static NotificationPreference NewMember() =>
        NotificationPreference.CreateDefault(NotificationPreferenceId.New(), Member, Now);

    /// <summary>A member who wants everything in the messages' category once a day.</summary>
    private static NotificationPreference OnceADay()
    {
        var member = NewMember();
        member.SetCategory(CategoryPreference.Create("communities", useDigest: true));

        return member;
    }

    private static NotificationPreference WithoutDigest()
    {
        var member = NewMember();
        member.SetDigest(DigestFrequency.Off, 8, DayOfWeek.Monday);

        return member;
    }

    private Task<ChannelPlan> PushAsync(
        NotificationPreference? settings,
        DeliveryPolicy policy,
        NotificationStream? stream = null,
        DateTimeOffset? scheduledFor = null) =>
        PlanAsync(NotificationChannelKind.Push, settings, policy, stream, scheduledFor);

    private async Task<ChannelPlan> PlanAsync(
        NotificationChannelKind kind,
        NotificationPreference? settings,
        DeliveryPolicy policy,
        NotificationStream? stream = null,
        DateTimeOffset? scheduledFor = null)
    {
        var channel = Substitute.For<INotificationChannel>();
        channel.Kind.Returns(kind);
        channel.IsAvailable.Returns(true);

        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var rule = NotificationRule.Create(
            NotificationRuleId.New(),
            "some.rule",
            "SomeIntegrationEvent",
            "member",
            "some.template",
            "communities",
            NotificationPriority.Normal,
            policy,
            [NotificationChannelKind.InApp, kind],
            "Notifications",
            Now).Value;

        var plans = await new DeliveryPolicyResolver(new NotificationChannelRegistry([channel]), _throttle, clock)
            .ResolveAsync(
                NotificationRecipientContext.For(Member, settings, Defaults),
                rule,
                category: null,
                NotificationPriority.Normal,
                scheduledFor,
                stream);

        return plans.Single(plan => plan.Channel == kind);
    }

    /// <summary>One push for each stream, as if it all came within the hour, and any number of others.</summary>
    private sealed class CountingThrottle : INotificationThrottle
    {
        public HashSet<string> Streams { get; } = [];

        public int Pushes { get; private set; }

        public ValueTask<bool> TryAcquireAsync(
            UserId userId,
            NotificationChannelKind channel,
            NotificationPriority priority,
            CancellationToken cancellationToken = default)
        {
            if (channel == NotificationChannelKind.Push)
            {
                Pushes++;
            }

            return ValueTask.FromResult(true);
        }

        public ValueTask<bool> TryAcquireStreamAsync(
            UserId userId,
            NotificationChannelKind channel,
            string streamKey,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(Streams.Add(streamKey));
    }
}
