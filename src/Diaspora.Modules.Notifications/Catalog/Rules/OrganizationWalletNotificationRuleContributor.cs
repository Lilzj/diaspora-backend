using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Application.Consumers.Financial;
using Diaspora.Modules.Notifications.Extensibility.Routing;

namespace Diaspora.Modules.Notifications.Catalog.Rules;

/// <summary>
/// What the people who run an organization are told about its money (1 Jan 2027).
/// <para>
/// <b>A payment that came in stays in the app.</b> An event for a hundred people is a hundred payments, and each goes to
/// everybody who runs the organization. What one of them has to answer, or would want to stop, rings the phone.
/// </para>
/// </summary>
public sealed class OrganizationWalletNotificationRuleContributor : INotificationRuleContributor
{
    private static readonly NotificationChannelKind[] InApp = [NotificationChannelKind.InApp];

    private static readonly NotificationChannelKind[] InAppAndPush =
        [NotificationChannelKind.InApp, NotificationChannelKind.Push];

    private static readonly NotificationChannelKind[] Everywhere =
        [NotificationChannelKind.InApp, NotificationChannelKind.Push, NotificationChannelKind.Email];

    public string Module => NotificationsModuleMetadata.Name;

    public IEnumerable<NotificationRuleSeed> GetRules() =>
    [
        Rule(
            NotificationTemplateKeys.OrganizationWalletReceived,
            OrganizationWalletNoticeKinds.Received,
            NotificationPriority.Normal,
            InApp),
        Rule(
            NotificationTemplateKeys.OrganizationWalletAskedBack,
            OrganizationWalletNoticeKinds.AskedBack,
            NotificationPriority.High,
            Everywhere),

        // A minute, and no less: an appeal can have the same request turned down a second time.
        Rule(
            NotificationTemplateKeys.OrganizationWalletKept,
            OrganizationWalletNoticeKinds.Kept,
            NotificationPriority.Normal,
            InAppAndPush) with
        {
            DeduplicationWindow = TimeSpan.FromMinutes(1)
        },
        Rule(
            NotificationTemplateKeys.OrganizationWalletGivenBack,
            OrganizationWalletNoticeKinds.GivenBack,
            NotificationPriority.Normal,
            InApp),
        Rule(
            NotificationTemplateKeys.OrganizationWalletTakenBack,
            OrganizationWalletNoticeKinds.TakenBack,
            NotificationPriority.High,
            Everywhere),
        Rule(
            NotificationTemplateKeys.OrganizationWalletTakenOut,
            OrganizationWalletNoticeKinds.TakenOut,
            NotificationPriority.High,
            Everywhere),

        // None, for the reason that a member's own wallet has none: a freeze can be lifted within the minute.
        Rule(
            NotificationTemplateKeys.OrganizationWalletStatus,
            OrganizationWalletNoticeConsumer.WalletStatus,
            NotificationPriority.High,
            Everywhere) with
        {
            DeduplicationWindow = TimeSpan.Zero
        }
    ];

    private static NotificationRuleSeed Rule(
        string key, string audience, NotificationPriority priority, NotificationChannelKind[] channels) =>
        new()
        {
            Key = key,
            EventName = typeof(OrganizationWalletNoticeIntegrationEvent).FullName!,
            Audience = audience,
            TemplateKey = key,
            CategoryKey = NotificationCategoryKeys.Billing,
            Priority = priority,
            Channels = channels
        };
}
