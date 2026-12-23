using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Templates;

namespace Diaspora.Modules.Notifications.Catalog.Templates;

/// <summary>
/// The wording for Marketplace's and Housing's messages.
/// <para>
/// <b>The money templates declare the currency format and never pre-format.</b> An amount arrives as
/// "62000 GBP" and renders with the reader's own grouping while keeping the seller's currency —
/// because the amount is a fact about the listing and the punctuation is a fact about the reader.
/// Formatting a British price with a naira sign because the reader is Nigerian would be far worse
/// than an unfamiliar separator.
/// </para>
/// </summary>
public sealed class CommerceNotificationTemplateContributor : INotificationTemplateContributor
{
    public string Module => NotificationsModuleMetadata.Name;

    public IEnumerable<NotificationTemplateSeed> GetTemplates()
    {
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.MarketplaceOfferReceived,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/marketplace/{listingid}",
            Description = "Somebody made an offer on a member's listing.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Toyota Corolla 2018" },
                new TemplateVariableSeed
                {
                    Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "7500 GBP"
                },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "New offer on your listing",
                    Body = "You have an offer of {amount} on \"{listingtitle}\".",
                    ShortBody = "New offer of {amount} on \"{listingtitle}\"."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.MarketplaceOfferAccepted,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.High,
            RouteTemplate = "/marketplace/{listingid}",
            Description = "A seller accepted a member's offer.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Toyota Corolla 2018" },
                new TemplateVariableSeed
                {
                    Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "7500 GBP"
                },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your offer was accepted",
                    Body = "Your offer of {amount} for \"{listingtitle}\" was accepted. Arrange collection with the seller.",
                    ShortBody = "Your offer for \"{listingtitle}\" was accepted."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.MarketplaceReservationConfirmed,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.High,
            RouteTemplate = "/marketplace/{listingid}",
            Description = "A buyer reserved stock.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "quantity", Format = TemplateVariable.NumberFormat, Sample = "2"
                },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Reservation confirmed",
                    Body = "You have reserved {quantity} item. The seller has been told.",

                    // The plural form: chosen when the count is not one. Everything the module does
                    // about pluralisation is these two strings.
                    PluralBody = "You have reserved {quantity} items. The seller has been told.",
                    ShortBody = "Reservation confirmed."
                }
            ]
        };

        // 22 Dec 2026. What ended an offer or a reservation, told to the side that did not end it. They name the
        // listing and no other member, and none of them gives a reason somebody else wrote.
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.MarketplaceOfferWithdrawn,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/marketplace/{listingid}",
            Description = "A buyer took back their offer on a member's listing.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Toyota Corolla 2018" },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Offer withdrawn",
                    Body = "A buyer has withdrawn their offer on \"{listingtitle}\". You do not need to answer it.",
                    ShortBody = "A buyer has withdrawn their offer on \"{listingtitle}\"."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.MarketplaceOfferItemSold,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/marketplace/{listingid}",
            Description = "A listing sold to somebody else while a member's offer on it was open.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Toyota Corolla 2018" },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "The item has sold",
                    Body = "\"{listingtitle}\" has sold to somebody else, so your offer on it has ended.",
                    ShortBody = "\"{listingtitle}\" has sold to somebody else."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.MarketplaceOfferSellerClosed,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/marketplace/{listingid}",
            Description = "A member's offer ended because the seller closed their account.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Toyota Corolla 2018" },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your offer has ended",
                    Body = "The seller of \"{listingtitle}\" has closed their account, so your offer on it has ended. "
                        + "It was not a decision about you.",
                    ShortBody = "The seller of \"{listingtitle}\" has closed their account."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.MarketplaceReservationCancelled,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.High,
            RouteTemplate = "/marketplace/{listingid}",
            Description = "A seller called off a member's reservation.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Toyota Corolla 2018" },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Reservation cancelled",
                    Body = "The seller has cancelled your reservation of \"{listingtitle}\", so there is nothing to collect.",
                    ShortBody = "Your reservation of \"{listingtitle}\" has been cancelled."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.MarketplaceReservationCancelledByBuyer,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.High,
            RouteTemplate = "/marketplace/{listingid}",
            Description = "A buyer called off a reservation of a member's listing.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Toyota Corolla 2018" },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Reservation cancelled",
                    Body = "A buyer has cancelled their reservation of \"{listingtitle}\", so you no longer need to hold it for them.",
                    ShortBody = "A buyer has cancelled their reservation of \"{listingtitle}\"."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.MarketplaceReservationSellerClosed,
            CategoryKey = NotificationCategoryKeys.Marketplace,
            Priority = NotificationPriority.High,
            RouteTemplate = "/marketplace/{listingid}",
            Description = "A member's reservation ended because the seller closed their account.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Toyota Corolla 2018" },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your reservation has ended",
                    Body = "The seller of \"{listingtitle}\" has closed their account, so your reservation of it has ended. "
                        + "It was not a decision about you.",
                    ShortBody = "The seller of \"{listingtitle}\" has closed their account."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.HousingViewingScheduled,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/housing/{listingid}",
            Description = "A landlord agreed a time to show a property.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "scheduledfor",
                    Format = TemplateVariable.DateTimeFormat,
                    Sample = "Saturday 16 March at 11:00"
                },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Viewing confirmed",
                    Body = "Your viewing is confirmed for {scheduledfor}, your local time. Open the listing for the address.",
                    ShortBody = "Viewing confirmed for {scheduledfor}."
                },
                new TemplateLocalizationSeed
                {
                    Language = "fr",
                    Title = "Visite confirmée",
                    Body = "Votre visite est confirmée pour le {scheduledfor}, à votre heure locale. Ouvrez l'annonce pour l'adresse.",
                    ShortBody = "Visite confirmée pour le {scheduledfor}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.HousingViewingReminder,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.Critical,
            RouteTemplate = "/housing/{listingid}",
            Description = "Sent three hours before a viewing.",
            Variables =
            [
                // "today at 11:00", or "tomorrow at 01:00" for a viewing just after midnight: the
                // words are written when the viewing is booked and counted from the day they arrive.
                new TemplateVariableSeed
                {
                    Name = "scheduledfor", Format = TemplateVariable.WhenFormat, Sample = "today at 11:00"
                },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Viewing {scheduledfor}",
                    Body = "Your viewing is {scheduledfor}, your local time. Open the listing for the address and directions.",
                    ShortBody = "Open the listing for the address and directions."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.HousingViewingCancelled,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/housing/{listingid}",
            Description = "A viewing still to come was called off. For the seeker.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Two-bedroom flat in Quatre Bornes" },
                new TemplateVariableSeed
                {
                    Name = "scheduledfor", Format = TemplateVariable.DateTimeFormat, Sample = "Sat 16 Mar · 11:00"
                },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Viewing cancelled",
                    Body = "Your viewing of \"{listingtitle}\" on {scheduledfor}, your local time, has been cancelled. "
                        + "You do not need to attend.",
                    ShortBody = "Your viewing of \"{listingtitle}\" on {scheduledfor} has been cancelled."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.HousingViewingCancelledBySeeker,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/housing/{listingid}",
            Description = "A seeker called off a viewing still to come. For the landlord.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Two-bedroom flat in Quatre Bornes" },
                new TemplateVariableSeed
                {
                    Name = "scheduledfor", Format = TemplateVariable.DateTimeFormat, Sample = "Sat 16 Mar · 11:00"
                },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Viewing cancelled",
                    Body = "A visitor has cancelled their viewing of \"{listingtitle}\" on {scheduledfor}, your local time.",
                    ShortBody = "A visitor has cancelled their viewing of \"{listingtitle}\" on {scheduledfor}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.HousingViewingRequestDeclined,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/housing/{listingid}",
            Description = "A landlord turned down a request before any time was agreed. For the seeker.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Two-bedroom flat in Quatre Bornes" },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Viewing request declined",
                    Body = "Your request to view \"{listingtitle}\" was declined, so no viewing has been arranged.",
                    ShortBody = "Your request to view \"{listingtitle}\" was declined."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.HousingViewingRequestLandlordClosed,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/housing/{listingid}",
            Description = "A request ended because the landlord closed their account. For the seeker.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Two-bedroom flat in Quatre Bornes" },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your viewing request has ended",
                    Body = "The landlord of \"{listingtitle}\" has closed their account, so nobody can answer your request to "
                        + "view it. It was not a decision about you.",
                    ShortBody = "The landlord of \"{listingtitle}\" has closed their account."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.HousingViewingRequestWithdrawn,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/housing/{listingid}",
            Description = "A seeker took back a request before any time was agreed. For the landlord.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Two-bedroom flat in Quatre Bornes" },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Viewing request withdrawn",
                    Body = "A member has withdrawn their request to view \"{listingtitle}\". You do not need to answer it.",
                    ShortBody = "A member has withdrawn their request to view \"{listingtitle}\"."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.HousingReservationConfirmed,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/housing/{listingid}",
            Description = "A seeker reserved a room or a unit.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "units", Format = TemplateVariable.NumberFormat, Sample = "1"
                },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Reservation confirmed",
                    Body = "Your reservation is confirmed. The landlord has been told.",
                    ShortBody = "Housing reservation confirmed."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.HousingReservationCancelled,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/housing/{listingid}",
            Description = "A housing reservation ended.",
            Variables =
            [
                new TemplateVariableSeed { Name = "outcome", Sample = "Withdrawn" },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Reservation ended",
                    Body = "Your housing reservation has ended ({outcome}). The listing is open again if you want to look.",
                    ShortBody = "Your housing reservation has ended."
                }
            ]
        };

        // 22 Dec 2026. The two endings the one above does not fit: the seeker's own, and the landlord's leaving.
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.HousingReservationWithdrawn,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/housing/{listingid}",
            Description = "A member took back their request for a landlord's home.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Two-bedroom flat, Curepipe" },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Request withdrawn",
                    Body = "A member has withdrawn their request for \"{listingtitle}\", so you no longer need to hold it for them.",
                    ShortBody = "A member has withdrawn their request for \"{listingtitle}\"."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.HousingReservationLandlordClosed,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/housing/{listingid}",
            Description = "A member's request for a home ended because the landlord closed their account.",
            Variables =
            [
                new TemplateVariableSeed { Name = "listingtitle", Sample = "Two-bedroom flat, Curepipe" },
                new TemplateVariableSeed { Name = "listingid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your request has ended",
                    Body = "The landlord of \"{listingtitle}\" has closed their account, so your request for it has ended. "
                        + "It was not a decision about you.",
                    ShortBody = "The landlord of \"{listingtitle}\" has closed their account."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.HousingLandlordVerified,
            CategoryKey = NotificationCategoryKeys.Housing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/profile",
            Description = "A landlord's verification was granted.",
            Variables =
            [
                new TemplateVariableSeed { Name = "landlordname", Sample = "Woolwich Lets" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You are verified as a landlord",
                    Body = "{landlordname} is now a verified landlord. Your listings will show the verified badge.",
                    ShortBody = "{landlordname} is now verified."
                }
            ]
        };
    }
}
