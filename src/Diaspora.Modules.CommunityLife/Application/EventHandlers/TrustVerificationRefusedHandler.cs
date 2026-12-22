using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using MediatR;

namespace Diaspora.Modules.CommunityLife.Application.EventHandlers;

/// <summary>
/// Applies Trust's three other outcomes: refused, taken back and run out. One class, because they are one
/// action with three names; the approval has its own handler.
/// </summary>
public sealed class TrustVerificationRefusedHandler :
    INotificationHandler<IntegrationEventNotification<VerificationRejectedIntegrationEvent>>,
    INotificationHandler<IntegrationEventNotification<VerificationRevokedIntegrationEvent>>,
    INotificationHandler<IntegrationEventNotification<VerificationExpiredIntegrationEvent>>
{
    private readonly TrustOutcomeApplier _outcomes;

    public TrustVerificationRefusedHandler(TrustOutcomeApplier outcomes) => _outcomes = outcomes;

    public Task Handle(
        IntegrationEventNotification<VerificationRejectedIntegrationEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var refusal = notification.IntegrationEvent;

        return _outcomes.ApplyAsync(
            refusal.VerificationId,
            OrganizationVerificationState.Rejected,
            badge: null,
            refusal.Details ?? refusal.ReasonCode,
            refusal.RejectedAt,
            cancellationToken);
    }

    public Task Handle(
        IntegrationEventNotification<VerificationRevokedIntegrationEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var withdrawal = notification.IntegrationEvent;

        return _outcomes.ApplyAsync(
            withdrawal.VerificationId,
            OrganizationVerificationState.Revoked,
            badge: null,
            withdrawal.Reason,
            withdrawal.RevokedAt,
            cancellationToken);
    }

    public Task Handle(
        IntegrationEventNotification<VerificationExpiredIntegrationEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var expiry = notification.IntegrationEvent;

        return _outcomes.ApplyAsync(
            expiry.VerificationId,
            OrganizationVerificationState.Expired,
            badge: null,
            "The verification has run out. Ask again to renew it.",
            expiry.ExpiredAt,
            cancellationToken);
    }
}
