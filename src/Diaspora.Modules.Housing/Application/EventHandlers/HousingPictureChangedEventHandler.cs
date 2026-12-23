using Diaspora.Application.Abstractions;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Events;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Listings;
using MediatR;

namespace Diaspora.Modules.Housing.Application.EventHandlers;

/// <summary>
/// Tells the other modules that the picture on a home's card can be another one now, or none.
/// <para>
/// Pictures are added and removed one at a time, which is no edit of the home, and Recommendations shows one from
/// a copy of its own. It went on showing a picture that the landlord had taken down.
/// </para>
/// <para>
/// <b>Said as an edit, and only while people can find the home.</b> A landlord who is still writing it adds many,
/// and nobody else has seen any of them.
/// </para>
/// </summary>
public sealed class HousingPictureChangedEventHandler :
    INotificationHandler<DomainEventNotification<HousingMediaAttachedDomainEvent>>,
    INotificationHandler<DomainEventNotification<HousingMediaDetachedDomainEvent>>
{
    private readonly HousingIntegrationEventRelay _relay;
    private readonly IHousingListingRepository _homes;

    public HousingPictureChangedEventHandler(HousingIntegrationEventRelay relay, IHousingListingRepository homes)
    {
        _relay = relay;
        _homes = homes;
    }

    public Task Handle(
        DomainEventNotification<HousingMediaAttachedDomainEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        return TellAsync(
            notification.DomainEvent.ListingId, notification.DomainEvent.Role, cancellationToken);
    }

    public Task Handle(
        DomainEventNotification<HousingMediaDetachedDomainEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        return TellAsync(
            notification.DomainEvent.ListingId, notification.DomainEvent.Role, cancellationToken);
    }

    /// <summary>A card shows the cover, or the first picture of the gallery where there is no cover.</summary>
    private async Task TellAsync(
        HousingListingId homeId, HousingMediaRole role, CancellationToken cancellationToken)
    {
        if (role is not (HousingMediaRole.Cover or HousingMediaRole.Gallery)
            || await _homes.GetAsync(homeId, cancellationToken) is not { IsDiscoverable: true } home)
        {
            return;
        }

        await _relay.PublishAsync(
            new HousingListingUpdatedDomainEvent
            {
                ListingId = home.Id,
                LandlordId = home.LandlordId,
                ChangedFields = ["Media"]
            },
            cancellationToken);
    }
}
