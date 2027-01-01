using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Templates;

namespace Diaspora.Modules.Notifications.Catalog.Templates;

/// <summary>
/// The words about an organization's money, for the people who run it (1 Jan 2027).
/// <para>
/// None of them says who paid or who took money out: the page that opens does, to whoever may see it. And what a locked
/// phone shows names neither the organization nor what was paid for, because that somebody belongs to a mosque, a union or
/// a support group is for them to say.
/// </para>
/// </summary>
public sealed class OrganizationWalletNotificationTemplateContributor : INotificationTemplateContributor
{
    private const string Payment = "/wallet/payments/{paymentintentid}";
    private const string Wallet = "/community-life/org/wallet/{organizationid}";

    private static readonly TemplateVariableSeed Organization = new() { Name = "organization", Sample = "Lagos Supper Club" };

    private static readonly TemplateVariableSeed OrganizationId = new() { Name = "organizationid", Sample = "8f2c" };

    private static readonly TemplateVariableSeed PaymentId = new() { Name = "paymentintentid", Sample = "8f2c" };

    private static readonly TemplateVariableSeed Description = new() { Name = "description", Sample = "Entry to Supper" };

    private static readonly TemplateVariableSeed Amount = new()
    {
        Name = "amount", Format = TemplateVariable.CurrencyFormat, Sample = "25.00 GBP"
    };

    public string Module => NotificationsModuleMetadata.Name;

    public IEnumerable<NotificationTemplateSeed> GetTemplates() =>
    [
        AboutPayment(
            NotificationTemplateKeys.OrganizationWalletReceived,
            NotificationPriority.Normal,
            "Somebody paid an organization that this member runs.",
            "An organisation was paid {amount}",
            "{description}: {amount} is in the wallet of {organization} now. If you cannot go through with it, open the "
                + "payment and give the money back.",
            "It is in the wallet of an organisation you help to run."),
        AboutPayment(
            NotificationTemplateKeys.OrganizationWalletAskedBack,
            NotificationPriority.High,
            "Somebody who paid an organization that this member runs asks for the money back.",
            "Somebody asks for {amount} back",
            "{description}: whoever paid {organization} asks for {amount} back. Any of you who run it can give it back. If "
                + "nobody does, Diaspora looks at it and decides.",
            "They paid an organisation you help to run. Open the payment to answer."),
        AboutPayment(
            NotificationTemplateKeys.OrganizationWalletKept,
            NotificationPriority.Normal,
            "Staff turned down a request for money that an organization was paid.",
            "A request for {amount} back was turned down",
            "{description}: Diaspora turned down the request to give {amount} back. The money stays in the wallet of "
                + "{organization}, unless they appeal and Diaspora decides otherwise.",
            "The money stays with an organisation you help to run."),
        AboutPayment(
            NotificationTemplateKeys.OrganizationWalletGivenBack,
            NotificationPriority.Normal,
            "Somebody else who runs an organization gave back what it was paid.",
            "{amount} was given back",
            "{description}: somebody who runs {organization} with you gave {amount} back to whoever paid it.",
            "It came from the wallet of an organisation you help to run."),
        AboutPayment(
            NotificationTemplateKeys.OrganizationWalletTakenBack,
            NotificationPriority.High,
            "Staff had a payment to an organization given back.",
            "Diaspora had {amount} given back",
            "{description}: Diaspora had {amount} given back to whoever paid it. It came out of the wallet of {organization}.",
            "It came from the wallet of an organisation you help to run."),
        new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.OrganizationWalletTakenOut,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.High,
            RouteTemplate = Wallet,
            Description = "An owner moved an organization's money into their own wallet.",
            Variables = [Organization, Amount, OrganizationId],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "{amount} was taken out of an organisation’s wallet",
                    Body = "An owner moved {amount} from the wallet of {organization} into their own. The wallet shows who it "
                        + "was, and when.",
                    ShortBody = "An owner of an organisation you help to run moved it into their own wallet."
                }
            ]
        },
        new NotificationTemplateSeed
        {
            Key = NotificationTemplateKeys.OrganizationWalletStatus,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = NotificationPriority.High,
            RouteTemplate = Wallet,
            Description = "An organization's wallet was frozen, closed or opened again, with the reason and what can be done.",
            Variables =
            [
                Organization,
                new TemplateVariableSeed { Name = "currency", Sample = "GBP" },
                new TemplateVariableSeed { Name = "statuslabel", Sample = "frozen" },
                new TemplateVariableSeed { Name = "reason", Sample = "Two payments were reported" },
                new TemplateVariableSeed
                {
                    Name = "nexttext",
                    IsRequired = false,
                    Sample = "Nobody can pay into it, and no money can leave it, until the freeze is lifted."
                },
                OrganizationId
            ],
            Localizations =
            [
                new TemplateLocalizationSeed
                {
                    Language = "en",
                    Title = "An organisation’s {currency} wallet is {statuslabel}",
                    Body = "This is the wallet of {organization}. Reason: {reason}. {nexttext}",
                    ShortBody = "You help to run the organisation. Open its wallet to read why."
                }
            ]
        }
    ];

    private static NotificationTemplateSeed AboutPayment(
        string key, NotificationPriority priority, string description, string title, string body, string shortBody) =>
        new()
        {
            Key = key,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = priority,
            RouteTemplate = Payment,
            Description = description,
            Variables = [Organization, Amount, Description, PaymentId],
            Localizations =
            [
                new TemplateLocalizationSeed { Language = "en", Title = title, Body = body, ShortBody = shortBody }
            ]
        };
}
