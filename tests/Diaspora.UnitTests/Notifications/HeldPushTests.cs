using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.Notifications;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// A push that waits for the member's daily one, from being held to being sent — 22 Dec 2026. Holding one
/// used to be final: it had no time to go out, and nothing looked at it again.
/// </summary>
public sealed class HeldPushTests
{
    private const NotificationChannelKind Push = NotificationChannelKind.Push;

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 19, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Morning = new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_held_push_has_a_time_to_go_out()
    {
        var push = Held().DeliveryFor(Push)!;

        push.Status.Should().Be(DeliveryStatus.Deferred);
        push.IsTerminal.Should().BeFalse();
        push.IsHeldForDigest.Should().BeTrue();
        push.NextAttemptAt.Should().Be(Morning);
    }

    [Fact]
    public void Held_again_it_waits_for_the_new_time()
    {
        var message = Held();

        message.HoldForDigest(Guid.NewGuid(), Push, Morning.AddDays(1), Morning);

        message.Deliveries.Should().ContainSingle();
        message.DeliveryFor(Push)!.IsHeldForDigest.Should().BeTrue();
        message.DeliveryFor(Push)!.NextAttemptAt.Should().Be(Morning.AddDays(1));
    }

    [Fact]
    public void One_message_carries_the_digest_and_the_others_are_part_of_it()
    {
        var digest = Guid.NewGuid();
        var newest = Held();
        var older = Held();

        newest.CarryDigest(Push, digest, Morning);
        older.FoldIntoDigest(Guid.NewGuid(), Push, digest, Morning);

        var carrier = newest.DeliveryFor(Push)!;
        carrier.CarriesDigest.Should().BeTrue();
        carrier.IsHeldForDigest.Should().BeFalse("it goes out now");
        carrier.NextAttemptAt.Should().Be(Morning);

        var folded = older.DeliveryFor(Push)!;
        folded.Status.Should().Be(DeliveryStatus.Digested);
        folded.CarriesDigest.Should().BeFalse();
        folded.DigestId.Should().Be(digest);
        folded.NextAttemptAt.Should().BeNull();
    }

    /// <summary>
    /// A second pass over the same messages, or another server's, would have to do one of these to send a
    /// second push.
    /// </summary>
    [Fact]
    public void What_has_gone_into_a_digest_cannot_be_held_or_carried_again()
    {
        var digest = Guid.NewGuid();
        var newest = Held();
        var older = Held();
        newest.CarryDigest(Push, digest, Morning);
        older.FoldIntoDigest(Guid.NewGuid(), Push, digest, Morning);

        foreach (var message in new[] { newest, older })
        {
            message.HoldForDigest(Guid.NewGuid(), Push, Morning.AddDays(1), Morning);
            message.CarryDigest(Push, Guid.NewGuid(), Morning);
        }

        newest.DeliveryFor(Push)!.DigestId.Should().Be(digest);
        newest.DeliveryFor(Push)!.NextAttemptAt.Should().Be(Morning);
        older.DeliveryFor(Push)!.Status.Should().Be(DeliveryStatus.Digested);
        older.DeliveryFor(Push)!.DigestId.Should().Be(digest);
    }

    /// <summary>
    /// How a push was held before 22 Dec 2026: part of a digest from the start, and of none in particular.
    /// Months of those are stored.
    /// </summary>
    [Fact]
    public void One_that_was_held_the_old_way_never_goes_out()
    {
        var message = NotificationLifecycleTests.Build();
        message.Queue(Guid.NewGuid(), Push, Now, Now);
        message.FoldIntoDigest(Guid.NewGuid(), Push, Guid.Empty, Now);

        message.HoldForDigest(Guid.NewGuid(), Push, Morning, Now);
        message.CarryDigest(Push, Guid.NewGuid(), Morning);

        var push = message.DeliveryFor(Push)!;
        push.IsHeldForDigest.Should().BeFalse();
        push.CarriesDigest.Should().BeFalse();
        push.Status.Should().Be(DeliveryStatus.Digested);
        push.NextAttemptAt.Should().BeNull();
    }

    /// <summary>A Low message has one attempt on its own. The push for twenty of them has three.</summary>
    [Fact]
    public void The_message_that_carries_a_digest_is_tried_again()
    {
        var message = Held(NotificationPriority.Low);
        message.CarryDigest(Push, Guid.NewGuid(), Morning);

        Fail(message);
        message.DeliveryFor(Push)!.Status.Should().Be(DeliveryStatus.Retrying);

        Fail(message);
        Fail(message);
        message.DeliveryFor(Push)!.Status.Should().Be(DeliveryStatus.Failed);
    }

    private static void Fail(Notification message)
    {
        message.BeginDelivery(Push, Morning).Should().BeTrue();
        message.RecordFailure(Push, Guid.NewGuid(), "Timeout", null, isPermanent: false, Morning);
    }

    private static Notification Held(NotificationPriority priority = NotificationPriority.Normal)
    {
        var message = NotificationLifecycleTests.Build(priority);
        message.HoldForDigest(Guid.NewGuid(), Push, Morning, Now);

        return message;
    }
}
