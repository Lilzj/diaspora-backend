using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Modules.Housing.Application.Services;
using Diaspora.Modules.Housing.Domain.Enums;
using MediatR;

namespace Diaspora.Modules.Housing.Application.EventHandlers;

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
            HousingVerificationState.Rejected,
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
            HousingVerificationState.Revoked,
            badge: null,
            withdrawal.Reason,
            withdrawal.RevokedAt,
            cancellationToken);
    }

    /// <summary>Clears the mark. Nobody refused anything, and Housing has no state of its own for this.</summary>
    public Task Handle(
        IntegrationEventNotification<VerificationExpiredIntegrationEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var expiry = notification.IntegrationEvent;

        return _outcomes.ApplyAsync(
            expiry.VerificationId,
            HousingVerificationState.Unverified,
            badge: null,
            "The verification has run out. Ask again to renew it.",
            expiry.ExpiredAt,
            cancellationToken);
    }
}
