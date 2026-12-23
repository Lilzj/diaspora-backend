using Diaspora.Application.Abstractions;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Events;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.SharedKernel.Identity;
using MediatR;

namespace Diaspora.Modules.Marketplace.Application.EventHandlers;

/// <summary>
/// Tells the other modules when people can no longer find a listing, and when they can again.
/// <para>
/// Recommendations suggests listings from a copy of its own, and saved searches are matched when one is
/// published. Neither heard what staff decided: that a listing was hidden, or that one held as it was
/// published had been cleared.
/// </para>
/// <para>
/// <b>Closing is said as an edit, and opening as a publication that is not the first.</b> Not as the archive or
/// a sale, which end a paid placement too. Only a publication carries all that a card shows, and the listing is
/// read back for it, so what is said is what is true after the change.
/// </para>
/// </summary>
public sealed class ListingDiscoverabilityEventHandler :
    INotificationHandler<DomainEventNotification<ListingModerationChangedDomainEvent>>,
    INotificationHandler<DomainEventNotification<ListingUpdatedDomainEvent>>,
    INotificationHandler<DomainEventNotification<ListingRestoredDomainEvent>>
{
    private readonly MarketplaceIntegrationEventRelay _relay;
    private readonly IMarketplaceListingRepository _listings;

    public ListingDiscoverabilityEventHandler(
        MarketplaceIntegrationEventRelay relay, IMarketplaceListingRepository listings)
    {
        _relay = relay;
        _listings = listings;
    }

    public Task Handle(
        DomainEventNotification<ListingModerationChangedDomainEvent> notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var decided = notification.DomainEvent;

        return (IsHidden(decided.PreviousState), IsHidden(decided.CurrentState)) switch
        {
            // Who decided is not said.
            (false, true) => _relay.PublishAsync(
                new ListingUpdatedDomainEvent
                {
                    ListingId = decided.ListingId,
                    SellerId = decided.SellerId,
                    ChangedFields = ["moderation"]
                },
                cancellationToken: cancellationToken),
            (true, false) => OpenAsync(decided.ListingId, cancellationToken),
            _ => Task.CompletedTask
        };
    }

    /// <summary>Only what opens it. An edit that closes it says so itself.</summary>
    public Task Handle(
        DomainEventNotification<ListingUpdatedDomainEvent> notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var edited = notification.DomainEvent;

        return edited.ChangedFields.Contains("visibility")
            ? OpenAsync(edited.ListingId, cancellationToken)
            : Task.CompletedTask;
    }

    public Task Handle(
        DomainEventNotification<ListingRestoredDomainEvent> notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        return OpenAsync(notification.DomainEvent.ListingId, cancellationToken);
    }

    private static bool IsHidden(ListingModerationState state) =>
        state is ListingModerationState.Hidden or ListingModerationState.Suspended;

    /// <summary>
    /// If people can find it now, and it is still for sale. It keeps the date it was published, because newer
    /// things are suggested first.
    /// </summary>
    private async Task OpenAsync(MarketplaceListingId listingId, CancellationToken cancellationToken)
    {
        var listing = await _listings.GetAsync(listingId, cancellationToken);

        if (listing is not
            {
                IsDiscoverable: true,
                Status: not (ListingStatus.Sold or ListingStatus.Expired),
                PublishedAt: { } publishedAt
            })
        {
            return;
        }

        await _relay.PublishAsync(
            new ListingPublishedDomainEvent
            {
                ListingId = listing.Id,
                SellerId = listing.SellerId,
                Title = listing.Title.Value,
                Slug = listing.Slug.Value,
                CategoryKey = listing.CategoryKey,
                CountryCode = listing.Location.CountryCode,
                IsFirstPublication = false,
                PublishedAt = publishedAt
            },
            cancellationToken);
    }
}
