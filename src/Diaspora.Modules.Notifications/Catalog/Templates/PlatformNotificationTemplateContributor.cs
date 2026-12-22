using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Templates;

namespace Diaspora.Modules.Notifications.Catalog.Templates;

/// <summary>
/// The wording for the platform's own messages: the welcome, the security warning, and the daily push.
/// <para>
/// <b>The access-state template is the most consequential text in the module.</b> It is Critical, it
/// bypasses every preference, and it is the only thing a suspended member receives. It says what
/// happened and where to go, and it deliberately does not say why — a reason written by a moderator
/// is for a moderator, and a member deserves the appeal route rather than a paraphrase of a case file.
/// </para>
/// </summary>
public sealed class PlatformNotificationTemplateContributor : INotificationTemplateContributor
{
    public string Module => NotificationsModuleMetadata.Name;

    public IEnumerable<NotificationTemplateSeed> GetTemplates()
    {
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.Welcome,
            CategoryKey = NotificationCategoryKeys.Platform,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/profile",
            Description = "The first message in a new member's inbox.",
            Variables =
            [
                new TemplateVariableSeed { Name = "fullname", Sample = "Adaeze" },
                new TemplateVariableSeed
                {
                    Name = "countryofresidence", IsRequired = false, Sample = "Canada"
                }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Welcome to Diaspora, {fullname}",
                    Body = "You are all set. Explore guides, jobs, housing and community near you, and verify your account to unlock more.",
                    ShortBody = "Welcome to Diaspora, {fullname}."
                },
                new TemplateLocalizationSeed
                {
                    Language = "fr",
                    Title = "Bienvenue sur Diaspora, {fullname}",
                    Body = "Tout est prêt. Découvrez les guides, les emplois, les logements et la communauté près de chez vous, et vérifiez votre compte pour en débloquer davantage.",
                    ShortBody = "Bienvenue sur Diaspora, {fullname}."
                }
            ],
            // ── The inbox line is not the email ───────────────────────────────────────
            //
            // A notification body is written to be read in a list, where the surrounding screen
            // supplies the context. An email arrives alone: it has to greet the member, say what
            // the product is for, and give them one thing to do. Without a variant the email would
            // carry the inbox one-liner under a subject that repeats it.
            Variants =
            [
                new TemplateVariantSeed
                {
                    Channel = NotificationChannelKind.Email,
                    Language = "en",
                    Title = "Welcome to Diaspora, {fullname}",
                    Body =
                        "Your account is ready.\n\n"
                        + "Diaspora brings together the things people need after a move: trusted "
                        + "local services, homes to rent, jobs, guides written by people who have "
                        + "already made the move, and the community around you.\n\n"
                        + "Verifying your account unlocks the rest — posting, selling, listing a "
                        + "property and messaging other members."
                },
                new TemplateVariantSeed
                {
                    Channel = NotificationChannelKind.Email,
                    Language = "fr",
                    Title = "Bienvenue sur Diaspora, {fullname}",
                    Body =
                        "Votre compte est prêt.\n\n"
                        + "Diaspora réunit ce dont on a besoin après un déménagement : des services "
                        + "locaux de confiance, des logements à louer, des emplois, des guides "
                        + "rédigés par des personnes déjà installées, et la communauté autour de "
                        + "vous.\n\n"
                        + "Vérifier votre compte débloque le reste : publier, vendre, proposer un "
                        + "logement et contacter les autres membres."
                }
            ],
            Actions =
            [
                new TemplateActionSeed
                {
                    Key = "verify",
                    Label = "Verify your account",
                    RouteTemplate = "/verification/country"
                }
            ]
        };

        // The daily or weekly push, when it stands for more than one message (22 Dec 2026). It has no words
        // for one: that keeps its own.
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.Digest,
            CategoryKey = NotificationCategoryKeys.Platform,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/notifications",
            Description = "The one push a day or a week that stands for several messages in the inbox.",
            Variables =
            [
                new TemplateVariableSeed { Name = "count", Format = TemplateVariable.NumberFormat, Sample = "3" },
                new TemplateVariableSeed { Name = "newest", Sample = "New match for Bicycles" },
                new TemplateVariableSeed { Name = "others", Format = TemplateVariable.NumberFormat, Sample = "2" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "{count} new notifications",
                    Body = "{newest}, and {others} more."
                },
                new TemplateLocalizationSeed
                {
                    Language = "fr",
                    Title = "{count} nouvelles notifications",
                    Body = "{newest}, et {others} autre.",
                    PluralBody = "{newest}, et {others} autres."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.AccessStateChanged,
            CategoryKey = NotificationCategoryKeys.Security,
            Priority = NotificationPriority.Critical,
            RouteTemplate = "/profile/trust-center",
            Description = "An account was suspended, restricted, disabled or reinstated.",

            // Never expires. The one message a member must still be able to find months later,
            // because it is the record of what happened to their account.
            RetentionPeriod = null,
            Variables =
            [
                new TemplateVariableSeed { Name = "currentstate", Sample = "Suspended" },
                new TemplateVariableSeed { Name = "previousstate", IsRequired = false }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your account status changed",
                    Body = "Your account is now {currentstate}. Open your Trust Centre to see what this means and how to respond.",
                    ShortBody = "Your account is now {currentstate}."
                },
                new TemplateLocalizationSeed
                {
                    Language = "fr",
                    Title = "Le statut de votre compte a changé",
                    Body = "Votre compte est maintenant {currentstate}. Ouvrez votre centre de confiance pour savoir ce que cela signifie et comment réagir.",
                    ShortBody = "Votre compte est maintenant {currentstate}."
                }
            ],
            Actions =
            [
                new TemplateActionSeed
                {
                    Key = "view",
                    Label = "Open Trust Centre",
                    RouteTemplate = "/profile/trust-center"
                }
            ]
        };

        // The same notice with the reason and the end date (7 Nov 2026). The one above said
        // "Your account is now Suspended" and nothing else: not why, not for how long.
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.AccessStateChangedWithReason,
            CategoryKey = NotificationCategoryKeys.Security,
            Priority = NotificationPriority.Critical,
            RouteTemplate = "/profile/trust-center",
            Description = "An account was suspended, restricted, disabled or reinstated, with the reason given and when it ends.",
            RetentionPeriod = null,
            Variables =
            [
                new TemplateVariableSeed { Name = "currentstate", Sample = "Suspended" },
                new TemplateVariableSeed { Name = "previousstate", IsRequired = false },
                new TemplateVariableSeed { Name = "reasontext", IsRequired = false, Sample = "The reason Diaspora gave: repeated scam adverts. " },
                new TemplateVariableSeed { Name = "untiltext", IsRequired = false, Sample = "It ends on 21 November 2026. " },
                new TemplateVariableSeed { Name = "nextsteps", IsRequired = false, Sample = "If you think this is a mistake, open Diaspora and appeal from the screen you see." }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your account status changed",
                    Body = "Your Diaspora account is now {currentstate}. {reasontext}{untiltext}{nextsteps}",
                    ShortBody = "Your account is now {currentstate}."
                }
            ]
        };

        // A role changed by staff, with the reason they gave (7 Nov 2026). Nothing told the member
        // before; they found out from what the app let them do.
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.RoleChanged,
            CategoryKey = NotificationCategoryKeys.Security,
            Priority = NotificationPriority.Critical,
            RouteTemplate = "/profile",
            Description = "Staff changed a member's platform role, with the reason given.",

            // Never expires: the record of who the member is on the platform, and since when.
            RetentionPeriod = null,
            Variables =
            [
                new TemplateVariableSeed { Name = "newrole", Sample = "a moderator" },
                new TemplateVariableSeed { Name = "previousrole", IsRequired = false, Sample = "a member" },
                new TemplateVariableSeed { Name = "reasontext", IsRequired = false, Sample = "The reason Diaspora gave: joining the moderation team. " }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your role on Diaspora changed",
                    Body = "You are now {newrole} on Diaspora, no longer {previousrole}. {reasontext}You have been signed out, so sign in again to continue. If you did not expect this, contact Diaspora support.",
                    ShortBody = "You are now {newrole} on Diaspora."
                }
            ]
        };

        // Signing in was paused after repeated wrong passwords (7 Dec 2026). The sign-in screen
        // gives every refusal one answer, so this is where the owner learns what happened — written
        // for both readers: the member who mistyped, and the member whose password is being guessed.
        // It names no address and no device, so it is safe on a lock screen.
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.SignInPaused,
            CategoryKey = NotificationCategoryKeys.Security,
            Priority = NotificationPriority.Critical,
            RouteTemplate = "/profile/account-security",
            Description = "Signing in to an account was paused after repeated wrong passwords.",
            Variables =
            [
                new TemplateVariableSeed { Name = "attempts", Sample = "5" },
                new TemplateVariableSeed { Name = "duration", Sample = "15 minutes" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Signing in to your account is paused",
                    Body = "The wrong password was entered for your Diaspora account {attempts} times in a row, so signing in is paused for {duration}. If that was you, wait and try again, or reset your password with \"Forgot password?\" on the sign-in screen. If it was not you, change your password now: somebody may be trying to get into your account. You stay signed in on your devices.",
                    ShortBody = "Signing in is paused for {duration} after {attempts} wrong passwords."
                }
            ]
        };
    }
}
