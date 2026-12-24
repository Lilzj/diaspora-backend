using Diaspora.Application.Abstractions;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Events;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Listings;
using MediatR;

namespace Diaspora.Modules.Housing.Application.EventHandlers;

/// <summary>
/// Tells the other modules when people can no longer find a home, and when they can again.
/// <para>
/// Recommendations suggests homes from a copy of its own. It heard of a home that was published, let or
/// deleted, and of no other change to who may find it.
/// </para>
/// <para>
/// <b>Closing is said as an edit, and opening as a publication that is not the first.</b> Neither is news, and
/// only a publication carries all that a card shows. The home is read back each time, so what is said is what
/// is true after the change.
/// </para>
/// </summary>
public sealed class HousingDiscoverabilityEventHandler :
    INotificationHandler<DomainEventNotification<HousingModerationChangedDomainEvent>>,
    INotificationHandler<DomainEventNotification<HousingListingStatusChangedDomainEvent>>,
    INotificationHandler<DomainEventNotification<HousingListingUpdatedDomainEvent>>,
    INotificationHandler<DomainEventNotification<HousingListingRestoredDomainEvent>>
{
    private readonly HousingIntegrationEventRelay _relay;
    private readonly IHousingListingRepository _homes;

    public HousingDiscoverabilityEventHandler(HousingIntegrationEventRelay relay, IHousingListingRepository homes)
    {
        _relay = relay;
        _homes = homes;
    }

    public Task Handle(
        DomainEventNotification<HousingModerationChangedDomainEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var decided = notification.DomainEvent;

        return (IsHidden(decided.PreviousState), IsHidden(decided.CurrentState)) switch
        {
            (false, true) => CloseAsync(decided.ListingId, decided.LandlordId, "Moderation", cancellationToken),
            (true, false) => OpenAsync(decided.ListingId, cancellationToken),
            _ => Task.CompletedTask
        };
    }

    /// <summary>Only the archive. A home comes back from it as a draft, and is published again.</summary>
    public Task Handle(
        DomainEventNotification<HousingListingStatusChangedDomainEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var moved = notification.DomainEvent;

        return moved.CurrentStatus == HousingListingStatus.Archived
            ? CloseAsync(moved.ListingId, moved.LandlordId, nameof(HousingListing.Status), cancellationToken)
            : Task.CompletedTask;
    }

    /// <summary>Only what opens it. An edit that closes it says so itself.</summary>
    public Task Handle(
        DomainEventNotification<HousingListingUpdatedDomainEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var edited = notification.DomainEvent;

        return edited.ChangedFields.Contains(nameof(HousingListing.Visibility))
            ? OpenAsync(edited.ListingId, cancellationToken)
            : Task.CompletedTask;
    }

    public Task Handle(
        DomainEventNotification<HousingListingRestoredDomainEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        return OpenAsync(notification.DomainEvent.ListingId, cancellationToken);
    }

    private static bool IsHidden(HousingModerationState state) =>
        state is HousingModerationState.Hidden or HousingModerationState.Suspended;

    /// <summary>Who did it is not said: it can be the member of staff who decided.</summary>
    private Task CloseAsync(
        HousingListingId homeId,
        LandlordProfileId landlordId,
        string changed,
        CancellationToken cancellationToken) =>
        _relay.PublishAsync(
            new HousingListingUpdatedDomainEvent
            {
                ListingId = homeId,
                LandlordId = landlordId,
                ChangedFields = [changed]
            },
            cancellationToken);

    /// <summary>
    /// If people can find it now, and nobody lives there. It keeps the date it was published, because newer
    /// things are suggested first.
    /// </summary>
    private async Task OpenAsync(HousingListingId homeId, CancellationToken cancellationToken)
    {
        var home = await _homes.GetAsync(homeId, cancellationToken);

        if (home is not
            {
                IsDiscoverable: true,
                Status: not HousingListingStatus.Occupied,
                PublishedAt: { } publishedAt
            })
        {
            return;
        }

        await _relay.PublishAsync(
            new HousingListingPublishedDomainEvent
            {
                ListingId = home.Id,
                LandlordId = home.LandlordId,
                Title = home.Title.Value,
                Slug = home.Slug.Value,
                AccommodationTypeKey = home.AccommodationTypeKey,
                CountryCode = home.Location.CountryCode,
                NeighborhoodAreaId = home.Location.NeighborhoodAreaId,
                IsFirstPublication = false,
                WasLet = false,
                PublishedAt = publishedAt
            },
            cancellationToken);
    }
}
