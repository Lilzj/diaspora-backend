using Diaspora.Application.Abstractions;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Events;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.SharedKernel.Identity;
using MediatR;

namespace Diaspora.Modules.Marketplace.Application.EventHandlers;

/// <summary>
/// Tells the other modules that a listing has another picture on its card now, or none.
/// <para>
/// Pictures are added and removed one at a time, which is no edit of the listing, and Recommendations shows one
/// from a copy of its own. It went on showing a picture that the seller had taken down.
/// </para>
/// <para>
/// <b>Said as an edit, and only while people can find the listing.</b> A seller who is still writing it can change
/// their mind many times, and nobody else has seen any of it.
/// </para>
/// </summary>
public sealed class ListingPictureChangedEventHandler :
    INotificationHandler<DomainEventNotification<ListingMediaAttachedDomainEvent>>,
    INotificationHandler<DomainEventNotification<ListingMediaDetachedDomainEvent>>
{
    private readonly MarketplaceIntegrationEventRelay _relay;
    private readonly IMarketplaceListingRepository _listings;

    public ListingPictureChangedEventHandler(
        MarketplaceIntegrationEventRelay relay, IMarketplaceListingRepository listings)
    {
        _relay = relay;
        _listings = listings;
    }

    public Task Handle(
        DomainEventNotification<ListingMediaAttachedDomainEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        return TellAsync(
            notification.DomainEvent.ListingId, notification.DomainEvent.Role, cancellationToken);
    }

    public Task Handle(
        DomainEventNotification<ListingMediaDetachedDomainEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        return TellAsync(
            notification.DomainEvent.ListingId, notification.DomainEvent.Role, cancellationToken);
    }

    /// <summary>A card shows the cover and no other picture.</summary>
    private async Task TellAsync(
        MarketplaceListingId listingId, ListingMediaRole role, CancellationToken cancellationToken)
    {
        if (role != ListingMediaRole.Cover
            || await _listings.GetAsync(listingId, cancellationToken) is not { IsDiscoverable: true } listing)
        {
            return;
        }

        await _relay.PublishAsync(
            new ListingUpdatedDomainEvent
            {
                ListingId = listing.Id,
                SellerId = listing.SellerId,
                ChangedFields = ["media"]
            },
            listing: listing,
            cancellationToken: cancellationToken);
    }
}
