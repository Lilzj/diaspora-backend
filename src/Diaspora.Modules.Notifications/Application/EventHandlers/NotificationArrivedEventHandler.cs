using Diaspora.Application.Abstractions;
using Diaspora.Modules.Notifications.Application.Services;
using Diaspora.Modules.Notifications.Domain.Events;

namespace Diaspora.Modules.Notifications.Application.EventHandlers;

/// <summary>
/// A message is in the inbox: move the badge.
/// <para>
/// <b>The counter is settled here rather than in the dispatcher, and inside the same unit of
/// work.</b> The badge and the message commit together or not at all — a member whose badge says one
/// and whose inbox shows nothing has stopped trusting both.
/// </para>
/// </summary>
public sealed class NotificationArrivedEventHandler
    : DomainEventHandler<NotificationArrivedDomainEvent>
{
    private readonly InboxCounterService _counters;

    public NotificationArrivedEventHandler(InboxCounterService counters) => _counters = counters;

    protected override Task HandleAsync(
        NotificationArrivedDomainEvent domainEvent, CancellationToken cancellationToken) =>
        _counters.RecordArrivalAsync(
            domainEvent.RecipientUserId,
            domainEvent.CategoryKey,
            domainEvent.ArrivedAt,
            cancellationToken);
}
