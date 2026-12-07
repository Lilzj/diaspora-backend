using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Domain.Identity.Events;
using Diaspora.Platform.Messaging;

namespace Diaspora.Application.Identity.EventHandlers;

/// <summary>
/// Announces the wrong password that pauses signing in, so the member is told (7 Dec 2026).
/// <para>
/// Every other wrong password is recorded and left at that. The one that starts a lockout is the
/// moment the member needs to know about: if it was them, why their right password is about to be
/// refused; if it was not, that somebody is guessing it.
/// </para>
/// <para>
/// <b>Published to the outbox, not sent from here, and the timing is why.</b> This runs inside the
/// sign-in request. An email sent from it would make the wrong password that starts a lockout
/// measurably slower for a registered address than for an unknown one — which is the enumeration
/// sign-in pays a dummy hash to prevent. An outbox row is written in the same save as the failure
/// itself; the notice goes out afterwards, on a background thread.
/// </para>
/// </summary>
public sealed class UserLoginFailedEventHandler : DomainEventHandler<UserLoginFailedDomainEvent>
{
    private readonly IIntegrationEventPublisher _integrationEvents;

    public UserLoginFailedEventHandler(IIntegrationEventPublisher integrationEvents)
    {
        _integrationEvents = integrationEvents;
    }

    protected override Task HandleAsync(
        UserLoginFailedDomainEvent domainEvent,
        CancellationToken cancellationToken)
    {
        if (!domainEvent.LockedOut || domainEvent.LockoutEndsAt is not { } pausedUntil)
        {
            return Task.CompletedTask;
        }

        return _integrationEvents.PublishAsync(new UserSignInPausedIntegrationEvent
        {
            UserId = domainEvent.UserId.Value,
            FailedAttempts = domainEvent.FailedAttempts,
            PausedAt = domainEvent.AttemptedAt,
            PausedUntil = pausedUntil
        }, cancellationToken);
    }
}
