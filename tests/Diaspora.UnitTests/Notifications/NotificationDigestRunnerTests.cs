using Diaspora.Contracts.Notifications.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Notifications.Application.Digests;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Domain.Catalog;
using Diaspora.Modules.Notifications.Domain.Digests;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.Errors;
using Diaspora.Modules.Notifications.Domain.Identifiers;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Digests;
using Diaspora.Modules.Notifications.Infrastructure.Digests;
using Diaspora.Modules.Notifications.Options;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// What becomes of a member's waiting messages when their daily push is due — 22 Dec 2026.
/// </summary>
public sealed class NotificationDigestRunnerTests
{
    private const NotificationChannelKind Push = NotificationChannelKind.Push;
    private const string Category = "communities";

    /// <summary>A minute past eight for a member in UTC, and the time their messages were held for.</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 8, 1, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Eight = new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NextDay = Eight.AddDays(1);

    private readonly UserId _member = UserId.New();
    private readonly NotificationPreference _settings;
    private readonly INotificationCategoryRepository _categories = Substitute.For<INotificationCategoryRepository>();
    private readonly INotificationDigestRepository _digests = Substitute.For<INotificationDigestRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly FakeGuidGenerator _guids = new();
    private readonly List<NotificationDigest> _made = [];

    private IDigestGenerator _generator;

    public NotificationDigestRunnerTests()
    {
        _settings = NotificationPreference.CreateDefault(NotificationPreferenceId.New(), _member, Now.AddDays(-30));

        _digests.AddAsync(Arg.Do<NotificationDigest>(_made.Add), Arg.Any<CancellationToken>());

        // The real one. It reads nothing when it is told which messages to use.
        _generator = new DefaultDigestGenerator(
            Substitute.For<INotificationChannels>(),
            _digests,
            Substitute.For<INotificationPreferenceRepository>(),
            Options.Create(new NotificationOptions()),
            _guids);
    }

    [Fact]
    public async Task Everything_that_waits_becomes_one_push_which_the_newest_carries()
    {
        var newest = Waiting("Road bike", Now.AddHours(-1));
        var middle = Waiting("A reply", Now.AddHours(-9));
        var oldest = Waiting("A badge", Now.AddHours(-20));

        (await RunAsync(newest, middle, oldest)).Should().BeTrue();

        var digest = _made.Should().ContainSingle().Subject;
        digest.TotalCount.Should().Be(3);
        digest.Entries.Select(entry => entry.Title).Should().Equal("Road bike", "A reply", "A badge");
        digest.Status.Should().Be(DigestStatus.Generated, "it has not gone out yet");

        PushOf(newest).CarriesDigest.Should().BeTrue();
        PushOf(newest).NextAttemptAt.Should().Be(Now);
        new[] { newest, middle, oldest }.Should().OnlyContain(message => PushOf(message).DigestId == digest.Id.Value);
        new[] { middle, oldest }.Should().OnlyContain(message => PushOf(message).Status == DeliveryStatus.Digested);

        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>The member had until morning to change their mind, or to read it.</summary>
    [Theory]
    [InlineData("daily push off", SuppressionReasons.DigestDisabled)]
    [InlineData("push off", SuppressionReasons.ChannelDisabled)]
    [InlineData("category muted", SuppressionReasons.CategoryMuted)]
    [InlineData("read", SuppressionReasons.NoLongerNew)]
    [InlineData("archived", SuppressionReasons.NoLongerNew)]
    [InlineData("expired", SuppressionReasons.NoLongerNew)]
    public async Task What_the_member_does_not_want_by_then_is_left_out(string change, string reason)
    {
        var message = Waiting("A reply", Now.AddHours(-9), expiresAt: change == "expired" ? Now.AddMinutes(-5) : null);
        Change(change, message);

        (await RunAsync(message)).Should().BeFalse();

        _made.Should().BeEmpty();
        PushOf(message).Status.Should().Be(DeliveryStatus.Suppressed);
        PushOf(message).ReasonCode.Should().Be(reason);
    }

    [Fact]
    public async Task What_has_been_read_is_not_counted_with_the_rest()
    {
        var read = Waiting("Road bike", Now.AddHours(-1));
        var unread = Waiting("A reply", Now.AddHours(-9));
        read.MarkRead("InApp", Now.AddMinutes(-30));

        (await RunAsync(read, unread)).Should().BeTrue();

        _made.Should().ContainSingle().Which.TotalCount.Should().Be(1);
        PushOf(unread).CarriesDigest.Should().BeTrue();
    }

    [Fact]
    public async Task A_category_the_member_may_not_mute_goes_out_all_the_same()
    {
        _settings.SetCategory(CategoryPreference.Create(Category, isMuted: true));
        _categories.FindByKeyAsync(Category, Arg.Any<CancellationToken>()).Returns(NotificationCategory.Create(
            NotificationCategoryId.New(),
            Category,
            "Communities",
            "Communities",
            NotificationPriority.Normal,
            Now,
            isMandatory: true).Value);

        (await RunAsync(Waiting("A reply", Now.AddHours(-9)))).Should().BeTrue();
    }

    [Fact]
    public async Task Do_not_disturb_keeps_it_for_the_next_day()
    {
        _settings.SetDoNotDisturb(true);

        await ShouldWaitUntilAsync(NextDay);
    }

    [Fact]
    public async Task Quiet_hours_set_since_keep_it_until_they_end()
    {
        _settings.SetQuietHours(true, 22, 10);

        await ShouldWaitUntilAsync(Eight.AddHours(2));
    }

    /// <summary>Held for eight o'clock in UTC, which is three in the morning in Bogotá.</summary>
    [Fact]
    public async Task A_member_who_has_travelled_gets_it_at_eight_where_they_are_now()
    {
        _settings.SetTimeZone("America/Bogota");

        await ShouldWaitUntilAsync(Eight.AddHours(5));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(4, false)]
    public async Task After_a_morning_with_no_server_it_goes_out_late_but_not_in_the_afternoon(int hours, bool goesOut)
    {
        var message = Waiting("A reply", Now.AddHours(-9));

        (await RunAtAsync(Now.AddHours(hours), message)).Should().Be(goesOut);

        PushOf(message).CarriesDigest.Should().Be(goesOut);
        PushOf(message).NextAttemptAt.Should().Be(goesOut ? Now.AddHours(hours) : NextDay);
    }

    [Fact]
    public async Task There_is_one_a_day_even_for_a_member_who_moved_the_hour()
    {
        _digests.ExistsSinceAsync(_member, Now.AddHours(-12), Arg.Any<CancellationToken>()).Returns(true);

        await ShouldWaitUntilAsync(NextDay);
    }

    [Fact]
    public async Task When_no_digest_can_be_made_everything_still_waits()
    {
        _generator = Substitute.For<IDigestGenerator>();
        _generator.GenerateAsync(Arg.Any<DigestRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<NotificationDigest>(NotificationErrors.DigestEmpty));

        var message = Waiting("A reply", Now.AddHours(-9));

        (await RunAsync(message)).Should().BeFalse();

        PushOf(message).IsHeldForDigest.Should().BeTrue();
        PushOf(message).NextAttemptAt.Should().Be(Eight, "the next pass tries again");
    }

    private void Change(string change, Notification message)
    {
        switch (change)
        {
            case "daily push off":
                _settings.SetDigest(DigestFrequency.Off, 8, DayOfWeek.Monday);
                break;
            case "push off":
                _settings.SetChannel(Push, isEnabled: false);
                break;
            case "category muted":
                _settings.SetCategoryEnabled(Category, isEnabled: false);
                break;
            case "read":
                message.MarkRead("InApp", Now.AddMinutes(-5));
                break;
            case "archived":
                message.Archive(ArchiveReason.Archived, byRecipient: true, Now.AddMinutes(-5));
                break;
        }
    }

    private async Task ShouldWaitUntilAsync(DateTimeOffset moment)
    {
        var message = Waiting("A reply", Now.AddHours(-9));

        (await RunAsync(message)).Should().BeFalse();

        _made.Should().BeEmpty();
        PushOf(message).IsHeldForDigest.Should().BeTrue();
        PushOf(message).NextAttemptAt.Should().Be(moment);

        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    private Task<bool> RunAsync(params Notification[] waiting) => RunAtAsync(Now, waiting);

    private Task<bool> RunAtAsync(DateTimeOffset moment, params Notification[] waiting)
    {
        var held = Substitute.For<IHeldNotifications>();
        held.ListHeldAsync(_member, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(waiting);

        var preferences = Substitute.For<INotificationPreferenceRepository>();
        preferences.FindAsync(_member, Arg.Any<CancellationToken>()).Returns(_settings);

        return new NotificationDigestRunner(
            held,
            preferences,
            _categories,
            _digests,
            _generator,
            _unitOfWork,
            Options.Create(new NotificationOptions()),
            _guids,
            new FakeClock(moment),
            NullLogger<NotificationDigestRunner>.Instance).RunAsync(_member);
    }

    private Notification Waiting(string title, DateTimeOffset createdAt, DateTimeOffset? expiresAt = null)
    {
        var message = Notification.Create(
            NotificationId.New(),
            _member,
            Category,
            NotificationPriority.Normal,
            "community.reply",
            "community.reply",
            NotificationSource.Create("Community", "CommunityCommentAddedIntegrationEvent", "comment", "42"),
            NotificationContent.Create(title, "Something happened."),
            DeepLink.TryCreate("/communities/42", "comment", "42"),
            createdAt,
            expiresAt).Value;

        message.HoldForDigest(Guid.NewGuid(), Push, Eight, createdAt);

        return message;
    }

    private static NotificationDelivery PushOf(Notification message) => message.DeliveryFor(Push)!;
}
