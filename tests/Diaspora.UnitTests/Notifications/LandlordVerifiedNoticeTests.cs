using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Modules.Notifications.Application.Consumers.Housing;
using Diaspora.Modules.Notifications.Application.Dispatch;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// "You are verified as a landlord" is said to a landlord who is — 22 Dec 2026. A check on one of their
/// properties travels on the same event and says nothing about them.
/// </summary>
public sealed class LandlordVerifiedNoticeTests
{
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task Only_a_check_on_the_landlord_tells_them_they_are_verified(bool aboutOneProperty, int told)
    {
        var dispatcher = Substitute.For<INotificationDispatcher>();

        await new LandlordVerifiedConsumer(dispatcher).Handle(
            new IntegrationEventNotification<LandlordVerifiedIntegrationEvent>(new LandlordVerifiedIntegrationEvent
            {
                LandlordId = Guid.NewGuid(),
                OwnerUserId = Guid.NewGuid(),
                LandlordName = "Harbour Lettings",
                LandlordKind = "EstateAgent",
                ListingId = aboutOneProperty ? Guid.NewGuid() : null,
                PreviousState = "Pending",
                CurrentState = "Verified",
                IsVerified = true,
                ChangedAt = DateTimeOffset.UtcNow
            }),
            CancellationToken.None);

        await dispatcher.ReceivedWithAnyArgs(told).DispatchAsync(default!, default);
    }
}
