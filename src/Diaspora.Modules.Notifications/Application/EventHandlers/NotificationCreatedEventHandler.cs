using Diaspora.Application.Abstractions;
using Diaspora.Modules.Notifications.Application.Services;
using Diaspora.Modules.Notifications.Domain.Events;

namespace Diaspora.Modules.Notifications.Application.EventHandlers;

/// <summary>
/// A message was addressed to a member: publish it, open the bucket. The badge moves when they have it, which
/// <see cref="NotificationArrivedEventHandler"/> sees to.
/// </summary>
public sealed class NotificationCreatedEventHandler
    : DomainEventHandler<NotificationCreatedDomainEvent>
{
    private readonly NotificationIntegrationEventRelay _relay;
    private readonly NotificationAnalyticsRecorder _analytics;

    public NotificationCreatedEventHandler(
        NotificationIntegrationEventRelay relay, NotificationAnalyticsRecorder analytics)
    {
        _relay = relay;
        _analytics = analytics;
    }

    protected override async Task HandleAsync(
        NotificationCreatedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        await _relay.PublishAsync(domainEvent, cancellationToken);

        await _analytics.RecordCreatedAsync(
            domainEvent.CategoryKey, domainEvent.TemplateKey, cancellationToken);
    }
}
