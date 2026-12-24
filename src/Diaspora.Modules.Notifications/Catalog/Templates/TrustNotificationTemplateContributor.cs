using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Templates;

namespace Diaspora.Modules.Notifications.Catalog.Templates;

/// <summary>
/// The wording for Trust's messages.
/// <para>
/// <b>Two languages ship, and the second one is not decoration.</b> A platform serving diasporas
/// whose members read French as a first language and English as a second needs the fallback chain
/// exercised in production from day one — a chain nothing uses is a chain nobody notices is broken.
/// Everything else falls back to English, which is honest: a wrong translation of "your verification
/// was rejected" is worse than an English one.
/// </para>
/// <para>
/// Every variable is declared, so publication refuses a template referencing one it does not have —
/// which is what stops a member receiving a message with a literal <c>{verificationType}</c> in it.
/// </para>
/// </summary>
public sealed class TrustNotificationTemplateContributor : INotificationTemplateContributor
{
    public string Module => NotificationsModuleMetadata.Name;

    public IEnumerable<NotificationTemplateSeed> GetTemplates()
    {
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.VerificationMoreInformation,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.High,
            RouteTemplate = "/profile/trust-center",
            Description = "A reviewer asked a member for more before deciding their verification.",
            Variables =
            [
                new TemplateVariableSeed { Name = "verificationtype", Sample = "Identity" },
                new TemplateVariableSeed { Name = "details", Sample = "A photo of the back of your residence card." }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your verification needs something more",
                    Body = "The reviewer of your {verificationtype} verification needs more before deciding. "
                        + "What they asked for: {details} Open your Trust Centre to send it.",
                    ShortBody = "Your {verificationtype} verification needs something more."
                }
            ]
        };

        // The rejection and the revocation with their reasons (7 Nov 2026). The originals passed a
        // reason the text never showed, and the reviewer's words went only into an email variant
        // that is never rendered.
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.VerificationRejectedWithReason,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.High,
            RouteTemplate = "/profile/trust-center",
            Description = "Trust rejected a member's verification, with the reason and the reviewer's words.",
            Variables =
            [
                new TemplateVariableSeed { Name = "verificationtype", Sample = "Identity" },
                new TemplateVariableSeed { Name = "reasontext", IsRequired = false, Sample = "The reason: the document could not be read. " },
                new TemplateVariableSeed { Name = "detailstext", IsRequired = false, Sample = "The photo of the document is blurred. " }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Verification could not be approved",
                    Body = "Your {verificationtype} verification was not approved. {reasontext}{detailstext}"
                        + "You can send it again, or appeal the decision from Profile, Appeals.",
                    ShortBody = "Your {verificationtype} verification was not approved."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.VerificationRevokedWithReason,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.Critical,
            RouteTemplate = "/profile/trust-center",
            Description = "Trust revoked a member's verification, with the reason.",
            Variables =
            [
                new TemplateVariableSeed { Name = "verificationtype", Sample = "Identity" },
                new TemplateVariableSeed { Name = "reasontext", IsRequired = false, Sample = "The reason given: the document was reported as forged. " }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "A verification was withdrawn",
                    Body = "Your {verificationtype} verification has been withdrawn. {reasontext}"
                        + "You can appeal the decision from Profile, Appeals.",
                    ShortBody = "Your {verificationtype} verification has been withdrawn."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.VerificationApproved,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.High,
            RouteTemplate = "/profile/trust-center",
            Description = "Trust approved a check on something a member runs or does.",
            Variables = [new TemplateVariableSeed { Name = "verificationtype", Sample = "business" }],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Verification approved",
                    Body = "Your {verificationtype} verification was approved."
                },
                new TemplateLocalizationSeed
                {
                    Language = "fr",
                    Title = "Vérification approuvée",
                    Body = "Votre vérification a été approuvée."
                }
            ]
        };

        // Says what verified members can do, and not what this one can: a suspended member's check can be approved
        // while the suspension stands. Somebody who was verified already gets it too, for a second country.
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.MemberVerified,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.High,
            RouteTemplate = "/profile/trust-center",
            Description = "Trust approved a check that verifies the member.",
            Variables = [new TemplateVariableSeed { Name = "verificationtype", Sample = "identity" }],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You are verified on Diaspora",
                    Body = "Your {verificationtype} verification was approved, and you are a verified member. "
                        + "Verified members can post, sell, list homes and advertise jobs.",
                    ShortBody = "Your {verificationtype} verification was approved."
                },
                new TemplateLocalizationSeed
                {
                    Language = "fr",
                    Title = "Votre compte Diaspora est vérifié",
                    Body = "Votre vérification a été approuvée et vous faites partie des membres vérifiés. Les membres "
                        + "vérifiés peuvent publier, vendre, proposer des logements et diffuser des offres d'emploi.",
                    ShortBody = "Votre vérification a été approuvée."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.PhoneConfirmed,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.High,
            RouteTemplate = "/profile/trust-center",
            Description = "A member confirmed their phone number.",
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your phone number is confirmed",
                    Body = "Thank you for confirming it. Your Trust Centre shows your other checks, and what each of "
                        + "them is for.",
                    ShortBody = "Your Trust Centre shows your other checks."
                },
                new TemplateLocalizationSeed
                {
                    Language = "fr",
                    Title = "Votre numéro de téléphone est confirmé",
                    Body = "Merci de l'avoir confirmé. Votre centre de confiance présente vos autres vérifications et "
                        + "explique à quoi sert chacune d'elles.",
                    ShortBody = "Votre centre de confiance présente vos autres vérifications."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.EmailConfirmed,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.High,
            RouteTemplate = "/profile/trust-center",
            Description = "A member confirmed their email address.",
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your email address is confirmed",
                    Body = "Thank you for confirming it. Your Trust Centre shows your other checks, and what each of "
                        + "them is for.",
                    ShortBody = "Your Trust Centre shows your other checks."
                },
                new TemplateLocalizationSeed
                {
                    Language = "fr",
                    Title = "Votre adresse e-mail est confirmée",
                    Body = "Merci de l'avoir confirmée. Votre centre de confiance présente vos autres vérifications et "
                        + "explique à quoi sert chacune d'elles.",
                    ShortBody = "Votre centre de confiance présente vos autres vérifications."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.VerificationApprovedInPart,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.High,
            RouteTemplate = "/profile/trust-center",
            Description = "Trust approved part of a member's verification, with what is still missing.",
            Variables =
            [
                new TemplateVariableSeed { Name = "verificationtype", Sample = "Identity" },
                new TemplateVariableSeed { Name = "detailstext", IsRequired = false, Sample = "The back of the card is missing. " }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Part of your verification was approved",
                    Body = "We could confirm part of your {verificationtype} verification, but not all of it, so nothing "
                        + "changes yet. {detailstext}You can send what is missing and ask again.",
                    ShortBody = "Part of your {verificationtype} verification was approved. Something is still missing."
                },
                new TemplateLocalizationSeed
                {
                    Language = "fr",
                    Title = "Une partie de votre vérification a été approuvée",
                    Body = "Nous avons pu confirmer une partie de votre vérification, mais pas la totalité : rien ne "
                        + "change pour l'instant. {detailstext}Vous pouvez envoyer ce qui manque et refaire votre demande.",
                    ShortBody = "Une partie de votre vérification a été approuvée. Il manque encore quelque chose."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.VerificationRejected,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.High,
            RouteTemplate = "/profile/trust-center",
            Description = "Trust rejected a member's verification.",
            Variables =
            [
                new TemplateVariableSeed { Name = "verificationtype", Sample = "Identity" },
                new TemplateVariableSeed { Name = "reasoncode", Sample = "DocumentUnreadable" },
                // What the reviewer wrote under "What the member is told". Optional, and empty
                // when they wrote nothing.
                new TemplateVariableSeed { Name = "details", IsRequired = false, Sample = "The photo of the document is blurred." }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Verification could not be approved",
                    Body = "Your {verificationtype} verification was not approved. Open your Trust Centre to see what to do next.",
                    ShortBody = "Your {verificationtype} verification was not approved."
                },
                new TemplateLocalizationSeed
                {
                    Language = "fr",
                    Title = "Vérification non approuvée",
                    Body = "Votre vérification {verificationtype} n'a pas été approuvée. Ouvrez votre centre de confiance pour connaître la suite.",
                    ShortBody = "Votre vérification {verificationtype} n'a pas été approuvée."
                }
            ],
            Variants =
            [
                new TemplateVariantSeed
                {
                    Channel = NotificationChannelKind.Email,
                    Language = "en",
                    Title = "Your Diaspora verification was not approved",
                    Body =
                        "We reviewed your {verificationtype} verification and could not approve it.\n\n"
                        + "{details}\n\n"
                        + "Open your Trust Centre in the Diaspora app to see the reason, then send "
                        + "it again or appeal the decision."
                },
                new TemplateVariantSeed
                {
                    Channel = NotificationChannelKind.Email,
                    Language = "fr",
                    Title = "Votre vérification Diaspora n'a pas été approuvée",
                    Body =
                        "Nous avons examiné votre vérification {verificationtype} et n'avons pas pu l'approuver.\n\n"
                        + "{details}\n\n"
                        + "Ouvrez votre centre de confiance dans l'application Diaspora pour en "
                        + "connaître la raison, puis renvoyez-la ou faites appel de la décision."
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

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.VerificationExpired,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.High,
            RouteTemplate = "/profile/trust-center",
            Description = "A granted verification lapsed because its evidence expired.",
            Variables =
            [
                new TemplateVariableSeed { Name = "verificationtype", Sample = "Residency" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Verification has expired",
                    Body = "Your {verificationtype} verification has expired. Renew it to keep the capabilities it unlocked.",
                    ShortBody = "Your {verificationtype} verification has expired."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.VerificationRevoked,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.Critical,
            RouteTemplate = "/profile/trust-center",
            Description = "A granted verification was withdrawn for cause.",
            Variables =
            [
                new TemplateVariableSeed { Name = "verificationtype", Sample = "Identity" },
                new TemplateVariableSeed { Name = "reason", IsRequired = false }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Verification withdrawn",
                    Body = "Your {verificationtype} verification has been withdrawn. Open your Trust Centre for the reason and how to appeal.",
                    ShortBody = "Your {verificationtype} verification was withdrawn."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.TrustLevelChanged,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/profile/trust-center",
            Description = "A member's trust level moved in either direction.",
            Variables =
            [
                new TemplateVariableSeed { Name = "currentlevel", Sample = "Trusted" },
                new TemplateVariableSeed { Name = "previouslevel", IsRequired = false }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your trust level is now {currentlevel}",
                    Body = "Your trust level changed from {previouslevel} to {currentlevel}. Your Trust Centre explains what that means.",
                    ShortBody = "Your trust level is now {currentlevel}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.BadgeAwarded,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.Low,
            RouteTemplate = "/profile/trust-center",
            Description = "Trust awarded a badge.",
            Variables =
            [
                new TemplateVariableSeed { Name = "badge", Sample = "Verified resident" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You earned a badge",
                    Body = "You have been awarded the {badge} badge.",
                    ShortBody = "You earned the {badge} badge."
                }
            ]
        };
    }
}
