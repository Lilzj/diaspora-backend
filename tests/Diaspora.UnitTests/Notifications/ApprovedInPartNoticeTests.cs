using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Modules.Notifications.Application.Consumers.Trust;
using Diaspora.Modules.Notifications.Application.Dispatch;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// "Your verification has been approved" is said to somebody whose check was — 23 Dec 2026. Part of an approval
/// travels on the same event and gives them nothing yet, so it has a message of its own.
/// </summary>
public sealed class ApprovedInPartNoticeTests
{
    [Theory]
    [InlineData(false, null, "member", null)]
    [InlineData(true, "The back of the card is missing", "member-in-part", "The back of the card is missing. ")]
    [InlineData(true, null, "member-in-part", "")]
    public async Task The_message_fits_what_was_approved(bool partial, string? details, string audience, string? said)
    {
        var dispatcher = Substitute.For<INotificationDispatcher>();

        await new VerificationApprovedConsumer(dispatcher).Handle(
            new IntegrationEventNotification<VerificationApprovedIntegrationEvent>(
                new VerificationApprovedIntegrationEvent
                {
                    VerificationId = Guid.NewGuid(),
                    UserId = Guid.NewGuid(),
                    VerificationType = "Identity",
                    Partial = partial,
                    Details = details,
                    ApprovedAt = DateTimeOffset.UtcNow
                }),
            CancellationToken.None);

        await dispatcher.Received(1).DispatchAsync(
            Arg.Is<NotificationTrigger>(trigger =>
                trigger.Audience == audience && Equals(trigger.Values.GetValueOrDefault("detailstext"), said)),
            Arg.Any<CancellationToken>());
    }
}
