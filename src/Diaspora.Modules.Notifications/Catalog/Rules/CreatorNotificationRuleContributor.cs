using Diaspora.Contracts.Creator.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Extensibility.Routing;

namespace Diaspora.Modules.Notifications.Catalog.Rules;

/// <summary>
/// What a creator is told about their application to be a verified creator (23 Dec 2026).
/// <para>
/// All of them alike, and filed with the identity check under what members read as "Verification". Each is
/// the answer somebody was waiting for, asks them for something, or takes something away, so none of them
/// waits for a digest.
/// </para>
/// </summary>
public sealed class CreatorNotificationRuleContributor : INotificationRuleContributor
{
    public string Module => NotificationsModuleMetadata.Name;

    public IEnumerable<NotificationRuleSeed> GetRules()
    {
        var decided = typeof(CreatorVerificationDecidedIntegrationEvent).FullName!;

        yield return Tell(decided, "application-approved", NotificationTemplateKeys.CreatorVerificationApproved);
        yield return Tell(decided, "application-refused", NotificationTemplateKeys.CreatorVerificationRefused);

        yield return Tell(
            decided,
            "application-refused-without-appeal",
            NotificationTemplateKeys.CreatorVerificationRefusedWithoutAppeal);

        yield return Tell(decided, "appeal-refused", NotificationTemplateKeys.CreatorVerificationAppealRefused);
        yield return Tell(decided, "verification-suspended", NotificationTemplateKeys.CreatorVerificationSuspended);
        yield return Tell(decided, "verification-ended", NotificationTemplateKeys.CreatorVerificationEnded);

        var asked = typeof(CreatorVerificationInformationRequestedIntegrationEvent).FullName!;

        yield return Tell(asked, "more-information", NotificationTemplateKeys.CreatorVerificationMoreInformation);

        yield return Tell(
            asked,
            "more-information-by-date",
            NotificationTemplateKeys.CreatorVerificationMoreInformationByDate);
    }

    private static NotificationRuleSeed Tell(string eventName, string audience, string key) => new()
    {
        Key = key,
        EventName = eventName,
        Audience = audience,
        TemplateKey = key,
        CategoryKey = NotificationCategoryKeys.Trust,
        Priority = NotificationPriority.High,
        Channels = [NotificationChannelKind.InApp, NotificationChannelKind.Push, NotificationChannelKind.Email],

        // A creator has one application for good. Any window would take a reviewer's second request for the
        // first one again, and lose it. The same request delivered twice is known by its event.
        DeduplicationWindow = TimeSpan.Zero
    };
}
