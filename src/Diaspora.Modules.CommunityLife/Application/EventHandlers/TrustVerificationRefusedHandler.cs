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
            new TrustOutcome
            {
                VerificationId = refusal.VerificationId,
                SubjectId = refusal.SubjectId,
                State = OrganizationVerificationState.Rejected,
                Reason = refusal.Details ?? refusal.ReasonCode,
                DecidedAt = refusal.RejectedAt
            },
            cancellationToken);
    }

    public Task Handle(
        IntegrationEventNotification<VerificationRevokedIntegrationEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var withdrawal = notification.IntegrationEvent;

        return _outcomes.ApplyAsync(
            new TrustOutcome
            {
                VerificationId = withdrawal.VerificationId,
                SubjectId = withdrawal.SubjectId,
                State = OrganizationVerificationState.Revoked,
                Reason = withdrawal.Reason,
                DecidedAt = withdrawal.RevokedAt
            },
            cancellationToken);
    }

    public Task Handle(
        IntegrationEventNotification<VerificationExpiredIntegrationEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var expiry = notification.IntegrationEvent;

        return _outcomes.ApplyAsync(
            new TrustOutcome
            {
                VerificationId = expiry.VerificationId,
                SubjectId = expiry.SubjectId,
                State = OrganizationVerificationState.Expired,
                Reason = "The verification has run out. Ask again to renew it.",
                DecidedAt = expiry.ExpiredAt
            },
            cancellationToken);
    }
}
