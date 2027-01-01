using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Templates;

namespace Diaspora.Modules.Notifications.Catalog.Templates;

/// <summary>
/// The wording for the Financial Platform's messages.
/// <para>
/// <b>Every amount is declared with the currency format and none is pre-formatted</b>, which is the
/// convention the commerce templates established and which matters more here than anywhere else on
/// the platform. An amount arrives as "1200 NGN" and renders with the reader's own grouping while
/// keeping the currency the transaction actually happened in. A receipt that silently restated a
/// naira donation in pounds because the reader's phone is British would be a false financial record.
/// </para>
/// <para>
/// <b>No template states a balance.</b> B15 owns five distinct balances — available, pending,
/// reserved, lifetime credits, lifetime debits — precisely because "you have £40" and "£40 of which
/// £15 is held against a pending capture" are different sentences and only one is honest. A
/// notification that picked one would be picking the dishonest one, so every template links to the
/// wallet instead of quoting it.
/// </para>
/// </summary>
public sealed class FinancialNotificationTemplateContributor : INotificationTemplateContributor
{
    public string Module => NotificationsModuleMetadata.Name;

    public IEnumerable<NotificationTemplateSeed> GetTemplates()
    {
        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.PaymentFailed,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.Critical,
            RouteTemplate = "/wallet/payments/{paymentintentid}",
            Description = "A payment attempt failed.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "1200 NGN"
                },

                // The provider's own words, passed through rather than mapped to a platform
                // vocabulary. "Insufficient funds" and "card expired" call for different actions and
                // a platform that flattened both to "payment failed" would make the member guess.
                new TemplateVariableSeed { Name = "reason", Sample = "Insufficient funds" },
                new TemplateVariableSeed { Name = "paymentintentid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Payment failed",
                    Body = "Your payment of {amount} did not go through: {reason}. Nothing was charged.",
                    ShortBody = "Your payment of {amount} did not go through."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.RefundIssued,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/wallet/payments/{paymentintentid}",
            Description = "A refund was issued against a payment.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "1200 NGN"
                },
                new TemplateVariableSeed { Name = "reason", Sample = "Order cancelled" },
                new TemplateVariableSeed { Name = "paymentintentid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Refund issued",
                    Body = "A refund of {amount} is on its way back to you. Reason: {reason}.",
                    ShortBody = "A refund of {amount} is on its way back to you."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.SubscriptionActivated,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/wallet/subscription",
            Description = "A subscription became active.",
            Variables =
            [
                new TemplateVariableSeed { Name = "tier", Sample = "Premium" },
                new TemplateVariableSeed { Name = "plancode", Sample = "premium-monthly" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "{tier} is active",
                    Body = "Your {tier} plan is active. Everything it includes is available now.",
                    ShortBody = "Your {tier} plan is active."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.SubscriptionEnded,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/wallet/subscription",
            Description = "A subscription ended, lapsed or was cancelled.",
            Variables =
            [
                new TemplateVariableSeed { Name = "tier", Sample = "Premium" },
                new TemplateVariableSeed { Name = "plancode", Sample = "premium-monthly" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your {tier} plan has ended",

                    // States what is true and does not sell. A member whose card expired and a member
                    // who cancelled deliberately both read this, and the second one being pitched to
                    // is how a billing category gets muted.
                    Body = "Your {tier} plan has ended. Your account and everything in it are unchanged.",
                    ShortBody = "Your {tier} plan has ended."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.PlacementActivated,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/wallet/placements/{placementid}",
            Description = "A purchased placement went live.",
            Variables =
            [
                new TemplateVariableSeed { Name = "kind", Sample = "Boost" },
                new TemplateVariableSeed { Name = "placementid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your {kind} is live",
                    Body = "Your {kind} is now running and will show in search and recommendations until it ends.",
                    ShortBody = "Your {kind} is now live."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.PlacementEnding,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/wallet/placements/{placementid}",
            Description = "A purchased placement ends in a few days.",
            Variables =
            [
                new TemplateVariableSeed { Name = "kind", Sample = "Boost" },
                new TemplateVariableSeed { Name = "endsat", Format = TemplateVariable.DateFormat, Sample = "4 Jan 2027" },
                new TemplateVariableSeed { Name = "placementid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your {kind} ends soon",
                    Body = "Your {kind} ends on {endsat}. You can add more days before then.",
                    ShortBody = "Your {kind} ends on {endsat}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.PlacementEnded,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/wallet/placements/{placementid}",
            Description = "A purchased placement finished.",
            Variables =
            [
                new TemplateVariableSeed { Name = "kind", Sample = "Boost" },
                new TemplateVariableSeed { Name = "placementid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your {kind} has finished",
                    Body = "Your {kind} has finished and is no longer affecting where your listing appears.",
                    ShortBody = "Your {kind} has finished."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.PlacementNotStarted,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/wallet/placements/{placementid}",
            Description = "A purchased placement ended before its first day.",
            Variables =
            [
                new TemplateVariableSeed { Name = "kind", Sample = "Boost" },
                new TemplateVariableSeed { Name = "placementid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your {kind} will not start",
                    Body = "Your {kind} was cancelled before its first day, so it will not start.",
                    ShortBody = "Your {kind} was cancelled before its first day."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.PlacementForfeited,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/wallet/placements/{placementid}",
            Description = "A purchased placement ended because what it promoted was taken down, and that decision stands.",
            Variables =
            [
                new TemplateVariableSeed { Name = "kind", Sample = "Boost" },
                new TemplateVariableSeed { Name = "placementid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your {kind} has ended",
                    Body = "What it promoted was taken down, and that decision stands. Your {kind} ended with it, and what "
                        + "you paid for it is not returned.",
                    ShortBody = "What it promoted was taken down, and that decision stands."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.DonationReceipt,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/wallet/receipts/{receiptreference}",
            Description = "A completed donation, receipted to the donor.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "5000 NGN"
                },
                new TemplateVariableSeed { Name = "receiptreference", Sample = "DN-2026-000481" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Thank you for your donation",
                    Body = "Your donation of {amount} is complete. Your receipt reference is {receiptreference}.",
                    ShortBody = "Your donation of {amount} is complete."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.ContributionReceipt,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/wallet/receipts/{receiptreference}",
            Description = "A completed community contribution, receipted to the contributor.",
            Variables =
            [
                // Not a currency variable, and that is the interesting one. Three of B15's five
                // contribution kinds are non-monetary — a pledge of goods, of time, of a skill — so
                // this renders "5000 NGN" for one and "12 hours" for another. A currency format
                // would have to invent a currency for the pledges that have none.
                new TemplateVariableSeed { Name = "contribution", Sample = "12 hours" },
                new TemplateVariableSeed { Name = "fundcode", Sample = "lagos-flood-relief" },
                new TemplateVariableSeed { Name = "receiptreference", Sample = "CN-2026-001204" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Thank you for your contribution",
                    Body = "Your contribution of {contribution} to {fundcode} is recorded. Your receipt reference is {receiptreference}.",
                    ShortBody = "Your contribution to {fundcode} is recorded."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.WalletStatusChanged,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/wallet",
            Description = "A member's wallet was frozen, closed or reactivated.",
            Variables =
            [
                new TemplateVariableSeed { Name = "status", Sample = "Frozen" },
                new TemplateVariableSeed { Name = "reason", Sample = "Under review" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your wallet is now {status}",
                    Body = "Your wallet status changed to {status}. Reason: {reason}.",
                    ShortBody = "Your wallet is now {status}."
                }
            ]
        };

        // ── Money due process (7 Nov 2026) ───────────────────────────────
        //
        // Everything the member needs is in the body and the push line: email variants are never
        // rendered and template actions are shown nowhere. Staff are never named.

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.WalletStatusChangedWithReason,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/wallet",
            Description = "A member's wallet was frozen, closed or reactivated, with the reason and what they can do.",
            Variables =
            [
                new TemplateVariableSeed { Name = "statuslabel", Sample = "frozen" },
                new TemplateVariableSeed { Name = "reason", Sample = "Two deposits were reversed by the card issuer" },
                new TemplateVariableSeed
                {
                    Name = "nexttext",
                    IsRequired = false,
                    Sample = "Money can still arrive, but none can leave. If you think this is wrong, you can appeal from Profile, Appeals."
                }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your wallet is now {statuslabel}",
                    Body = "Diaspora has made your wallet {statuslabel}. The reason: {reason}. {nexttext}",
                    ShortBody = "Your wallet is now {statuslabel}: {reason}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.RefundPayee,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/wallet",
            Description = "A refund took money back out of a member's wallet.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "25.00 GBP"
                },
                new TemplateVariableSeed { Name = "reasonlabel", Sample = "the payment was a duplicate" },
                new TemplateVariableSeed { Name = "returnedto", Sample = "the card or account you paid it in from" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "{amount} was taken out of your wallet",
                    Body = "{amount} has been taken out of your wallet and returned to {returnedto}, because the "
                        + "payment that put it there was refunded. The reason: {reasonlabel}. "
                        + "Your wallet's statement shows the entry.",
                    ShortBody = "{amount} was taken out of your wallet: {reasonlabel}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.RefundRequestDecided,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/wallet/payments/{paymentintentid}",
            Description = "Staff answered a member's refund request, with their note.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "25.00 GBP"
                },
                new TemplateVariableSeed { Name = "outcome", Sample = "turned down" },
                new TemplateVariableSeed
                {
                    Name = "notetext",
                    IsRequired = false,
                    Sample = "Diaspora's note: the boost ran for its full seven days. "
                },
                new TemplateVariableSeed
                {
                    Name = "nexttext",
                    IsRequired = false,
                    Sample = "If you think this is wrong, you can appeal from Profile, Appeals."
                },
                new TemplateVariableSeed { Name = "paymentintentid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Your refund request was {outcome}",
                    Body = "Diaspora {outcome} your request for a refund of {amount}. {notetext}{nexttext}",
                    ShortBody = "Your refund request for {amount} was {outcome}."
                }
            ]
        };

        // ── From one member's wallet into another's (1 Jan 2027) ─────────

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.DirectPaymentReceived,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/wallet/payments/{paymentintentid}",
            Description = "Another member paid this one from their wallet.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "25.00 GBP"
                },
                new TemplateVariableSeed { Name = "description", Sample = "Bicycle" },
                new TemplateVariableSeed { Name = "paymentintentid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You were paid {amount}",
                    Body = "{description}: another member paid you {amount}, and it is in your wallet now. "
                        + "If you cannot go through with it, open the payment and give the money back.",
                    ShortBody = "{amount} is in your wallet: {description}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.DirectPaymentSent,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/wallet/payments/{paymentintentid}",
            Description = "The receipt for paying another member from the wallet.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "25.00 GBP"
                },
                new TemplateVariableSeed { Name = "description", Sample = "Bicycle" },
                new TemplateVariableSeed { Name = "paymentintentid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You paid {amount}",
                    Body = "{description}: {amount} went from your wallet straight into the wallet of whoever offered it. "
                        + "Diaspora does not hold it in between. If something is wrong, open the payment and ask for it back.",
                    ShortBody = "You paid {amount}: {description}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.DirectPaymentReturned,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/wallet/payments/{paymentintentid}",
            Description = "Money paid to another member came back into the wallet.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "25.00 GBP"
                },
                new TemplateVariableSeed { Name = "description", Sample = "Bicycle" },
                new TemplateVariableSeed { Name = "whotext", Sample = "Whoever you paid gave it back to you." },
                new TemplateVariableSeed { Name = "paymentintentid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "{amount} is back in your wallet",
                    Body = "{description}: {amount} that you paid is back in your wallet. {whotext}",
                    ShortBody = "{amount} is back in your wallet: {description}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.DirectPaymentAskedBack,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.High,
            RouteTemplate = "/wallet/payments/{paymentintentid}",
            Description = "Somebody who paid this member asks for the money back.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "25.00 GBP"
                },
                new TemplateVariableSeed { Name = "description", Sample = "Bicycle" },
                new TemplateVariableSeed { Name = "reasontext", IsRequired = false, Sample = "They say that they paid twice. " },
                new TemplateVariableSeed { Name = "paymentintentid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "Somebody asks for {amount} back",
                    Body = "{description}: whoever paid you asks for {amount} back. {reasontext}"
                        + "You can give it back yourself. If you do not, Diaspora looks at it and decides.",
                    ShortBody = "Whoever paid you asks for {amount} back: {description}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.DirectPaymentKept,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.Normal,
            RouteTemplate = "/wallet/payments/{paymentintentid}",
            Description = "Staff turned down a request for money that this member was paid.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "25.00 GBP"
                },
                new TemplateVariableSeed { Name = "description", Sample = "Bicycle" },
                new TemplateVariableSeed { Name = "paymentintentid", Sample = "8f2c" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "You keep the {amount}",
                    Body = "{description}: Diaspora turned down the request to give {amount} back. The money stays yours, "
                        + "unless they appeal and Diaspora decides otherwise.",
                    ShortBody = "The request to give {amount} back was turned down: {description}."
                }
            ]
        };

        // ── Money security (BSEC-007, 10 Nov 2026) ───────────────────────
        //
        // Two templates in the security category rather than billing. Both are written to be read
        // by somebody who did NOT do the thing being described, because that is the only reader who
        // needs them: they lead with what happened, name what the member would recognise, and end
        // with the one action that stops it. Neither mentions step-up, because a member reading
        // this at midnight does not care how the platform is built.

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.PayoutDestinationAdded,
            CategoryKey = NotificationCategoryKeys.Security,
            Priority = NotificationPriority.Critical,
            RouteTemplate = "/wallet/payout-accounts",
            Description = "Somewhere new was added for a member's money to go.",
            Variables =
            [
                new TemplateVariableSeed { Name = "label", Sample = "GTBank •••3421" },
                new TemplateVariableSeed { Name = "kind", Sample = "bank account" },
                new TemplateVariableSeed { Name = "currency", Sample = "NGN" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "A new payout account was added",
                    Body = "A {kind} ({label}) was added to your Diaspora wallet for payouts in "
                        + "{currency}. If you added it, there is nothing to do. If you did not, "
                        + "remove it from Wallet, Payout accounts and change your password straight "
                        + "away — somebody else may be signed in to your account.",
                    ShortBody = "A new payout account was added: {label}."
                }
            ]
        };

        yield return new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.WithdrawalRequested,
            CategoryKey = NotificationCategoryKeys.Security,
            Priority = NotificationPriority.Critical,
            RouteTemplate = "/wallet",
            Description = "Somebody asked to take money out of a member's wallet.",
            Variables =
            [
                new TemplateVariableSeed
                {
                    Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "250.00 NGN"
                },
                new TemplateVariableSeed { Name = "destination", Sample = "GTBank •••3421" }
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "{amount} was requested from your wallet",
                    Body = "A payout of {amount} to {destination} was requested from your Diaspora "
                        + "wallet. If that was you, nothing more is needed. If it was not, cancel it "
                        + "from Wallet now — a request can still be cancelled until a provider "
                        + "picks it up — and change your password.",
                    ShortBody = "{amount} was requested from your wallet."
                }
            ]
        };
    }
}
