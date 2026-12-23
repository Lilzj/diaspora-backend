using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Community.V1.Events;
using Diaspora.Modules.Community.Application.Services;
using Diaspora.Modules.Community.Domain.Enums;
using Diaspora.Modules.Community.Domain.Moderation;
using Diaspora.Modules.Notifications.Application.Consumers.Community;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// Which decisions about a post or a comment its author hears of — 23 Dec 2026.
/// <para>
/// Two lists have to agree and live in two modules. Notifications decides who is written to. Community shows a
/// member the decisions about their own content, in their download and in what a deletion keeps, and must show no
/// others: an approval they were never told of says that somebody reported them.
/// </para>
/// </summary>
public sealed class CommunityModerationNoticeTests
{
    public static TheoryData<ModerationActionType> EveryAction => [.. Enum.GetValues<ModerationActionType>()];

    [Theory]
    [MemberData(nameof(EveryAction))]
    public async Task A_member_is_shown_exactly_the_decisions_they_were_written_to_about(ModerationActionType action)
    {
        var dispatcher = new RecordingDispatcher();

        await new CommunityModerationConsumer(dispatcher).Handle(
            new IntegrationEventNotification<CommunityModerationDecidedIntegrationEvent>(Decided(action)),
            CancellationToken.None);

        ModerationDecision.ToldToTheAuthor.Contains(action).Should().Be(
            dispatcher.Told.Count == 1,
            "'{0}' is in the member's own lists if, and only if, they were sent a notice about it", action);
    }

    private static CommunityModerationDecidedIntegrationEvent Decided(ModerationActionType action) => new()
    {
        DecisionId = Guid.NewGuid(),
        ContentType = "post",
        ContentId = Guid.NewGuid(),
        Action = CommunityWireNames.ToWire(action),
        Source = CommunityWireNames.ToWire(ModerationSource.Staff),
        ModeratorId = Guid.NewGuid(),
        ContentAuthorId = Guid.NewGuid(),
        Reason = "It gives somebody's address."
    };

    private sealed class RecordingDispatcher : INotificationDispatcher
    {
        public List<NotificationTrigger> Told { get; } = [];

        public Task<Result<NotificationDispatchResult>> DispatchAsync(
            NotificationTrigger trigger, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(trigger);

            Told.Add(trigger);

            return Task.FromResult(Result.Success(NotificationDispatchResult.Nothing(trigger.RecipientUserId)));
        }

        public Task CallOffAsync(
            UserId recipientUserId,
            string sourceModule,
            string subjectType,
            string subjectId,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
