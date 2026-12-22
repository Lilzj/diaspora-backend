using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Application.Consumers.Identity;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Extensibility.Realtime;
using Diaspora.Modules.Notifications.Realtime;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// An erasure closes the account on its way out, and that move must not reach the member as a closure
/// — 21 Dec 2026. Until then the Critical "Disabled… appeal" notice went out on day thirty, inviting
/// somebody who asked to leave to appeal their own deletion, at an address that was no longer theirs.
/// </summary>
public sealed class AccountErasureNoticeTests
{
    private static readonly Guid Member = Guid.Parse("44444444-4444-4444-4444-444444444444");

    [Fact]
    public async Task The_move_that_closes_an_erased_account_tells_nobody_anything()
    {
        var dispatcher = new RecordingDispatcher();
        var realtime = Substitute.For<IRealtimeNotifier>();

        await Consume(dispatcher, realtime, Moved(UserAccessStateChangedIntegrationEvent.AccountErasedReason));

        dispatcher.Triggers.Should().BeEmpty();
        await realtime.DidNotReceiveWithAnyArgs().SendToUserAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task A_closure_by_staff_is_still_told_with_the_way_to_appeal_it()
    {
        var dispatcher = new RecordingDispatcher();
        var realtime = Substitute.For<IRealtimeNotifier>();

        await Consume(dispatcher, realtime, Moved("AccountDisabled"));

        dispatcher.Triggers.Should().ContainSingle()
            .Which.Values["nextsteps"].Should().Be(
                "If you think this is a mistake, open Diaspora and appeal from the screen you see.");
        await realtime.ReceivedWithAnyArgs(1).SendToUserAsync(default!, default!, default!, default);
    }

    private static UserAccessStateChangedIntegrationEvent Moved(string reason) => new()
    {
        UserId = Member,
        FromState = "Verified",
        ToState = "Disabled",
        Reason = reason
    };

    private static Task Consume(
        RecordingDispatcher dispatcher, IRealtimeNotifier realtime, UserAccessStateChangedIntegrationEvent integrationEvent) =>
        new UserAccessStateChangedConsumer(dispatcher, new AccessStateRealtimeRelay(realtime))
            .Handle(
                new IntegrationEventNotification<UserAccessStateChangedIntegrationEvent>(integrationEvent),
                CancellationToken.None);

    private sealed class RecordingDispatcher : INotificationDispatcher
    {
        private readonly List<NotificationTrigger> _triggers = [];

        public IReadOnlyList<NotificationTrigger> Triggers => _triggers;

        public Task<Result<NotificationDispatchResult>> DispatchAsync(
            NotificationTrigger trigger, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(trigger);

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
