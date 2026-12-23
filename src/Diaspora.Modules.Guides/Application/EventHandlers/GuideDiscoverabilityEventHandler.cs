using Diaspora.Application.Abstractions;
using Diaspora.Modules.Guides.Domain.Events;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Guides.Domain.Identifiers;
using MediatR;

namespace Diaspora.Modules.Guides.Application.EventHandlers;

/// <summary>
/// Tells the other modules when people can no longer find a guide, and when they can again.
/// <para>
/// Recommendations suggests guides from a copy of its own. It heard of one that was published, archived or
/// deleted. It did not hear of one that staff hid, nor of one that came back.
/// </para>
/// <para>
/// <b>Closing is said as an edit, and opening as a publication that is not the first.</b> Not as the archive,
/// which takes back its author's points too. Only a publication carries all that a card shows, and the guide is
/// read back for it, so what is said is what is true after the change.
/// </para>
/// </summary>
public sealed class GuideDiscoverabilityEventHandler :
    INotificationHandler<DomainEventNotification<GuideHiddenDomainEvent>>,
    INotificationHandler<DomainEventNotification<GuideUnhiddenDomainEvent>>,
    INotificationHandler<DomainEventNotification<GuideMetadataUpdatedDomainEvent>>,
    INotificationHandler<DomainEventNotification<GuideRestoredDomainEvent>>,
    INotificationHandler<DomainEventNotification<GuideUndeletedDomainEvent>>
{
    private readonly GuideIntegrationEventRelay _relay;
    private readonly IGuideRepository _guides;

    public GuideDiscoverabilityEventHandler(GuideIntegrationEventRelay relay, IGuideRepository guides)
    {
        _relay = relay;
        _guides = guides;
    }

    /// <summary>Who hid it is not said.</summary>
    public Task Handle(
        DomainEventNotification<GuideHiddenDomainEvent> notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        return _relay.PublishAsync(
            new GuideMetadataUpdatedDomainEvent
            {
                GuideId = notification.DomainEvent.GuideId,
                ChangedFields = ["moderation"]
            },
            cancellationToken);
    }

    public Task Handle(
        DomainEventNotification<GuideUnhiddenDomainEvent> notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        return OpenAsync(notification.DomainEvent.GuideId, cancellationToken);
    }

    /// <summary>Only what opens it. An edit that closes it says so itself.</summary>
    public Task Handle(
        DomainEventNotification<GuideMetadataUpdatedDomainEvent> notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var edited = notification.DomainEvent;

        return edited.ChangedFields.Contains("visibility")
            ? OpenAsync(edited.GuideId, cancellationToken)
            : Task.CompletedTask;
    }

    public Task Handle(
        DomainEventNotification<GuideRestoredDomainEvent> notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        return OpenAsync(notification.DomainEvent.GuideId, cancellationToken);
    }

    public Task Handle(
        DomainEventNotification<GuideUndeletedDomainEvent> notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        return OpenAsync(notification.DomainEvent.GuideId, cancellationToken);
    }

    /// <summary>
    /// If people can find it now. It keeps the date it was published, because newer things are suggested first.
    /// </summary>
    private async Task OpenAsync(GuideId guideId, CancellationToken cancellationToken)
    {
        var guide = await _guides.GetAsync(guideId, cancellationToken);

        if (guide is not { IsDiscoverable: true, PublishedAt: { } publishedAt })
        {
            return;
        }

        await _relay.PublishAsync(
            new GuidePublishedDomainEvent
            {
                GuideId = guide.Id,
                AuthorId = guide.AuthorId,
                Slug = guide.Slug.Value,
                Title = guide.Title.Value,
                CategoryKey = guide.CategoryKey,
                CountryCode = guide.Location.CountryCode,
                Language = guide.Language.Code,
                Version = guide.CurrentVersion,
                PublishedAt = publishedAt,
                IsFirstPublication = false
            },
            cancellationToken);
    }
}
