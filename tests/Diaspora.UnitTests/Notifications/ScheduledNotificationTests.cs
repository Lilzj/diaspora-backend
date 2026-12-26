using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.Events;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// A message written days before its moment (25 Dec 2026): nobody has it until then, and on the day it is new.
/// </summary>
public sealed class ScheduledNotificationTests
{
    private const NotificationChannelKind InApp = NotificationChannelKind.InApp;

    private static readonly DateTimeOffset Now = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Due = Now.AddDays(3);

    [Fact]
    public void Until_its_moment_it_is_in_nobodys_inbox()
    {
        var message = Scheduled();

        message.Status.Should().Be(NotificationStatus.Scheduled);
        message.IsUnread.Should().BeFalse();
        message.IsLive.Should().BeFalse();
        message.DomainEvents.OfType<NotificationCreatedDomainEvent>().Should().ContainSingle();
        message.DomainEvents.OfType<NotificationArrivedDomainEvent>().Should().BeEmpty("that is what counts it");
    }

    /// <summary>Each would lower a figure that it has not raised, or use it up before anybody has seen it.</summary>
    [Fact]
    public void Until_its_moment_nothing_else_can_happen_to_it()
    {
        var message = Scheduled();
        message.ClearDomainEvents();

        Result[] answers =
        [
            message.MarkRead("InApp", Now),
            message.MarkUnread(),
            message.RecordClick("view", "Push", Now),
            message.Dismiss(Now),
            message.Archive(ArchiveReason.Archived, byRecipient: true, Now),
            message.Archive(ArchiveReason.Expired, byRecipient: false, Now.AddYears(2)),
            message.Unarchive(),
            message.Pin(),
            message.Star()
        ];

        answers.Should().OnlyContain(answer => answer.IsFailure);
        message.Status.Should().Be(NotificationStatus.Scheduled);
        message.Engagement.IsOpened.Should().BeFalse();
        message.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void At_its_moment_it_is_new_and_it_comes_once()
    {
        var message = Scheduled();
        message.ClearDomainEvents();

        message.Arrive(Due.AddSeconds(-1)).Should().BeFalse();
        message.Arrive(Due.AddSeconds(20)).Should().BeTrue();

        message.IsUnread.Should().BeTrue();
        message.CreatedAt.Should().Be(Due.AddSeconds(20), "that is the order of the inbox");
        message.DomainEvents.Should().ContainSingle()
            .Which.Should().BeOfType<NotificationArrivedDomainEvent>()
            .Which.ArrivedAt.Should().Be(Due.AddSeconds(20));

        message.Arrive(Due.AddSeconds(50)).Should().BeFalse();
    }

    [Fact]
    public void Any_other_message_has_arrived_when_it_is_written()
    {
        var message = NotificationLifecycleTests.Build();
        message.Queue(Guid.NewGuid(), InApp, Now, Now);

        message.DomainEvents.OfType<NotificationArrivedDomainEvent>().Should().ContainSingle();
        message.Arrive(Now.AddDays(1)).Should().BeFalse();
    }

    [Fact]
    public void Called_off_before_its_moment_it_was_never_there()
    {
        var message = Scheduled();
        message.ClearDomainEvents();
        var revision = message.Revision;

        message.CallOff("CalledOff", Now.AddDays(1)).IsSuccess.Should().BeTrue();

        message.IsDeleted.Should().BeTrue();
        message.Deliveries.Should().HaveCount(2)
            .And.OnlyContain(delivery => delivery.Status == DeliveryStatus.Suppressed);
        message.DomainEvents.Should().BeEmpty("nobody had it, so there is nothing to count down");
        message.Revision.Should().BeGreaterThan(revision, "a sweep that read it a moment ago may not send it");
    }

    /// <summary>One that was planned before 25 Dec 2026 is an ordinary message, which its reader has.</summary>
    [Fact]
    public void Called_off_when_somebody_has_it_it_leaves_the_inbox()
    {
        var message = NotificationLifecycleTests.Build();
        message.Queue(Guid.NewGuid(), InApp, Due, Now);

        message.CallOff("CalledOff", Now.AddDays(1)).IsSuccess.Should().BeTrue();

        message.Status.Should().Be(NotificationStatus.Expired);
        message.IsDeleted.Should().BeFalse();
        message.DomainEvents.OfType<NotificationArchivedDomainEvent>().Should().ContainSingle()
            .Which.WasUnread.Should().BeTrue();
    }

    private static Notification Scheduled()
    {
        var message = NotificationLifecycleTests.Build(isScheduled: true);

        message.Queue(Guid.NewGuid(), InApp, Due, Now);
        message.Queue(Guid.NewGuid(), NotificationChannelKind.Push, Due, Now);

        return message;
    }
}
