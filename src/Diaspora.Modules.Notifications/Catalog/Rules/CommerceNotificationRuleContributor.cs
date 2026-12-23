using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Marketplace.V1.Events;

// Two modules publish a contract with this name; each alias names one of them, which is the same
// collision the rules themselves key on the namespace-qualified name to avoid.
using HousingReservationCancelled = Diaspora.Contracts.Housing.V1.Events.ReservationCancelledIntegrationEvent;
using MarketplaceReservationCancelled = Diaspora.Contracts.Marketplace.V1.Events.ReservationCancelledIntegrationEvent;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Extensibility.Routing;

namespace Diaspora.Modules.Notifications.Catalog.Rules;

/// <summary>
/// How Marketplace's and Housing's published facts become messages.
/// <para>
/// <b>One contributor for both, because the collision is the interesting part.</b> Marketplace and
/// Housing each publish a <c>ReservationCancelledIntegrationEvent</c>, and Jobs and Marketplace each
/// publish an <c>OfferAcceptedIntegrationEvent</c>. Rules key on the namespace-qualified name, which
/// is why they cannot cross — and having the two sets in one file is what makes that visible to the
/// next person editing them.
/// </para>
/// </summary>
public sealed class CommerceNotificationRuleContributor : INotificationRuleContributor
{
    private static readonly NotificationChannelKind[] Everywhere =
        [NotificationChannelKind.InApp, NotificationChannelKind.Push, NotificationChannelKind.Email];

    private static readonly NotificationChannelKind[] InAppAndPush =
        [NotificationChannelKind.InApp, NotificationChannelKind.Push];

    public string Module => NotificationsModuleMetadata.Name;

    public IEnumerable<NotificationRuleSeed> GetRules()
    {
        yield return new NotificationRuleSeed
        {
            Key = "marketplace.offer.received",
            EventName = typeof(OfferCreatedIntegrationEvent).FullName!,
            Audience = "seller",
            TemplateKey = NotificationTemplateKeys.MarketplaceOfferReceived,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush,

            // No effect: the consumer groups offers on the listing, and a window is not applied to a
            // message with a group key. A listing attracting six offers in an evening is six entries.
            DeduplicationWindow = TimeSpan.FromMinutes(15)
        };

        yield return new NotificationRuleSeed
        {
            Key = "marketplace.offer.accepted",
            EventName = typeof(OfferAcceptedIntegrationEvent).FullName!,
            Audience = "buyer",
            TemplateKey = NotificationTemplateKeys.MarketplaceOfferAccepted,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.High,
            Channels = Everywhere
        };

        yield return new NotificationRuleSeed
        {
            Key = "marketplace.reservation.confirmed",
            EventName = typeof(ListingReservedIntegrationEvent).FullName!,
            Audience = "buyer",
            TemplateKey = NotificationTemplateKeys.MarketplaceReservationConfirmed,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.High,
            Channels = InAppAndPush
        };

        // 22 Dec 2026. What ends an offer or a reservation without the person reading it having done anything. A
        // refusal is not among them: see the consumer.
        //
        // The inbox only for an offer a buyer took back. The seller has nothing left to answer.
        yield return new NotificationRuleSeed
        {
            Key = "marketplace.offer.withdrawn",
            EventName = typeof(OfferRejectedIntegrationEvent).FullName!,
            Audience = "seller",
            TemplateKey = NotificationTemplateKeys.MarketplaceOfferWithdrawn,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.Normal,
            Channels = [NotificationChannelKind.InApp]
        };

        yield return new NotificationRuleSeed
        {
            Key = "marketplace.offer.item-sold",
            EventName = typeof(OfferRejectedIntegrationEvent).FullName!,
            Audience = "buyer-item-sold",
            TemplateKey = NotificationTemplateKeys.MarketplaceOfferItemSold,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush
        };

        yield return new NotificationRuleSeed
        {
            Key = "marketplace.offer.seller-closed",
            EventName = typeof(OfferRejectedIntegrationEvent).FullName!,
            Audience = "buyer-seller-closed",
            TemplateKey = NotificationTemplateKeys.MarketplaceOfferSellerClosed,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush
        };

        // High, like the confirmation they undo: somebody may be about to set out, or to turn another buyer away.
        yield return new NotificationRuleSeed
        {
            Key = "marketplace.reservation.cancelled",
            EventName = typeof(MarketplaceReservationCancelled).FullName!,
            Audience = "buyer",
            TemplateKey = NotificationTemplateKeys.MarketplaceReservationCancelled,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.High,
            Channels = InAppAndPush
        };

        yield return new NotificationRuleSeed
        {
            Key = "marketplace.reservation.cancelled.by-buyer",
            EventName = typeof(MarketplaceReservationCancelled).FullName!,
            Audience = "seller",
            TemplateKey = NotificationTemplateKeys.MarketplaceReservationCancelledByBuyer,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.High,
            Channels = InAppAndPush
        };

        yield return new NotificationRuleSeed
        {
            Key = "marketplace.reservation.seller-closed",
            EventName = typeof(MarketplaceReservationCancelled).FullName!,
            Audience = "buyer-seller-closed",
            TemplateKey = NotificationTemplateKeys.MarketplaceReservationSellerClosed,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.High,
            Channels = InAppAndPush
        };

        // The platform's hour for a viewing and for its reminder, and it holds nothing back: a viewing is given
        // its time once and cannot be moved. If it ever can, do what the interview rules and their consumer do.
        yield return new NotificationRuleSeed
        {
            Key = "housing.viewing.scheduled",
            EventName = typeof(ViewingScheduledIntegrationEvent).FullName!,
            Audience = "seeker",
            TemplateKey = NotificationTemplateKeys.HousingViewingScheduled,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.High,
            Channels = Everywhere
        };

        yield return new NotificationRuleSeed
        {
            Key = "housing.viewing.reminder",
            EventName = typeof(ViewingScheduledIntegrationEvent).FullName!,
            Audience = "seeker-reminder",
            TemplateKey = NotificationTemplateKeys.HousingViewingReminder,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.Critical,
            Policy = DeliveryPolicy.Scheduled,

            // Three hours before. A viewing is local and short-notice in a way an interview is not,
            // and a day-before reminder is one somebody has already forgotten by the morning.
            Offset = TimeSpan.FromHours(-3),
            Channels = Everywhere
        };

        // 22 Dec 2026. What ends a viewing without the person reading it having done anything. One that was
        // agreed is worth every channel for the seeker, as its confirmation was: they may be about to travel.
        // High and not Critical, because it is about an hour still to come and can wait for morning.
        yield return new NotificationRuleSeed
        {
            Key = "housing.viewing.cancelled",
            EventName = typeof(ViewingCompletedIntegrationEvent).FullName!,
            Audience = "seeker",
            TemplateKey = NotificationTemplateKeys.HousingViewingCancelled,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.High,
            Channels = Everywhere
        };

        yield return new NotificationRuleSeed
        {
            Key = "housing.viewing.cancelled.by-seeker",
            EventName = typeof(ViewingCompletedIntegrationEvent).FullName!,
            Audience = "landlord",
            TemplateKey = NotificationTemplateKeys.HousingViewingCancelledBySeeker,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.High,
            Channels = InAppAndPush
        };

        // A request nobody had agreed to: nobody is about to leave the house, so nothing here is urgent.
        yield return new NotificationRuleSeed
        {
            Key = "housing.viewing.request.declined",
            EventName = typeof(ViewingCompletedIntegrationEvent).FullName!,
            Audience = "seeker-request",
            TemplateKey = NotificationTemplateKeys.HousingViewingRequestDeclined,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush
        };

        yield return new NotificationRuleSeed
        {
            Key = "housing.viewing.request.landlord-closed",
            EventName = typeof(ViewingCompletedIntegrationEvent).FullName!,
            Audience = "seeker-request-landlord-closed",
            TemplateKey = NotificationTemplateKeys.HousingViewingRequestLandlordClosed,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush
        };

        // The inbox only. The landlord was not buzzed when the request came, and has nothing to do about it now.
        yield return new NotificationRuleSeed
        {
            Key = "housing.viewing.request.withdrawn",
            EventName = typeof(ViewingCompletedIntegrationEvent).FullName!,
            Audience = "landlord-request",
            TemplateKey = NotificationTemplateKeys.HousingViewingRequestWithdrawn,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.Normal,
            Channels = [NotificationChannelKind.InApp]
        };

        yield return new NotificationRuleSeed
        {
            Key = "housing.reservation.confirmed",
            EventName = typeof(HousingReservedIntegrationEvent).FullName!,
            Audience = "seeker",
            TemplateKey = NotificationTemplateKeys.HousingReservationConfirmed,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.High,
            Channels = Everywhere
        };

        yield return new NotificationRuleSeed
        {
            Key = "housing.reservation.cancelled",
            EventName = typeof(HousingReservationCancelled).FullName!,
            Audience = "seeker",
            TemplateKey = NotificationTemplateKeys.HousingReservationCancelled,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.High,
            Channels = Everywhere
        };

        // 22 Dec 2026. The landlord is holding a home for somebody who no longer wants it. Nobody is on their way,
        // so it can wait its turn.
        yield return new NotificationRuleSeed
        {
            Key = "housing.reservation.withdrawn",
            EventName = typeof(HousingReservationCancelled).FullName!,
            Audience = "landlord",
            TemplateKey = NotificationTemplateKeys.HousingReservationWithdrawn,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush
        };

        // As far as the one it is instead of: somebody may have stopped looking for a home.
        yield return new NotificationRuleSeed
        {
            Key = "housing.reservation.landlord-closed",
            EventName = typeof(HousingReservationCancelled).FullName!,
            Audience = "seeker-landlord-closed",
            TemplateKey = NotificationTemplateKeys.HousingReservationLandlordClosed,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.High,
            Channels = Everywhere
        };

        yield return new NotificationRuleSeed
        {
            Key = "housing.landlord.verified",
            EventName = typeof(LandlordVerifiedIntegrationEvent).FullName!,
            Audience = "landlord-verified",
            TemplateKey = NotificationTemplateKeys.HousingLandlordVerified,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.Normal,
            Channels = InAppAndPush
        };
    }
}
