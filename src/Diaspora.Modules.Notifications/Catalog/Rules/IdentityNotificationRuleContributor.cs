using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Application.Consumers.Identity;
using Diaspora.Modules.Notifications.Extensibility.Routing;

namespace Diaspora.Modules.Notifications.Catalog.Rules;

/// <summary>
/// How Identity's published facts become messages.
/// <para>
/// <b>The access-state rule is the archetypal Critical one and the reason the priority exists.</b> A
/// member whose account has just been restricted must be told whatever their quiet hours say and
/// whatever they have muted — because the alternative is discovering it when something they were
/// relying on stops working, with no explanation and no route to appeal.
/// </para>
/// </summary>
public sealed class IdentityNotificationRuleContributor : INotificationRuleContributor
{
    public string Module => NotificationsModuleMetadata.Name;

    public IEnumerable<NotificationRuleSeed> GetRules()
    {
        yield return new NotificationRuleSeed
        {
            Key = "platform.welcome",
            EventName = typeof(UserRegisteredIntegrationEvent).FullName!,
            Audience = "member",
            TemplateKey = NotificationTemplateKeys.Welcome,
            CategoryKey = NotificationCategoryKeys.Platform,
            Priority = NotificationPriority.Normal,
            // ── In the inbox and in the mailbox ───────────────────────────────────────
            //
            // In-app only meant the welcome was seen by members who came back, and missed
            // precisely the ones who did not. A member registers, closes the app, and the platform
            // never speaks to them again — the onboarding message being the one piece of mail that
            // exists to prevent that.
            //
            // Not Push: a notification permission prompt has not been answered this early, and a
            // welcome is not worth spending the one prompt a member will grant.
            Channels = [NotificationChannelKind.InApp, NotificationChannelKind.Email],

            // Never expires. It is the first thing in a member's inbox and the only place the
            // platform introduces itself.
            RetentionPeriod = null
        };

        yield return new NotificationRuleSeed
        {
            Key = "security.access.changed",
            EventName = typeof(UserAccessStateChangedIntegrationEvent).FullName!,
            Audience = "member",
            TemplateKey = NotificationTemplateKeys.AccessStateChangedWithReason,
            CategoryKey = NotificationCategoryKeys.Security,
            Priority = NotificationPriority.Critical,
            Channels =
            [
                NotificationChannelKind.InApp,
                NotificationChannelKind.Push,
                NotificationChannelKind.Email
            ],

            // No window. Restricting an account and giving it back are both news, however close together: with
            // the platform's hour here, the last its owner heard was that they were suspended.
            DeduplicationWindow = TimeSpan.Zero
        };

        // A check on the member: a reviewer opens it, and it passes or it does not. That can take minutes, and
        // Trust's own notice gives the answer, so an hour of them is one message. What the member does
        // themselves never gets here: the consumer leaves it out.
        yield return new NotificationRuleSeed
        {
            Key = "security.access.progressed",
            EventName = typeof(UserAccessStateChangedIntegrationEvent).FullName!,
            Audience = UserAccessStateChangedConsumer.Progress,
            TemplateKey = NotificationTemplateKeys.AccessStateChangedWithReason,
            CategoryKey = NotificationCategoryKeys.Security,
            Priority = NotificationPriority.Critical,
            Channels =
            [
                NotificationChannelKind.InApp,
                NotificationChannelKind.Push,
                NotificationChannelKind.Email
            ],
            DeduplicationWindow = TimeSpan.FromHours(1)
        };

        // A role changed by staff (7 Nov 2026). Critical like the access notice: it is a change
        // staff made to the member's account, and the member is told whatever their settings say.
        yield return new NotificationRuleSeed
        {
            Key = "security.role.changed",
            EventName = typeof(UserRoleChangedIntegrationEvent).FullName!,
            Audience = "member",
            TemplateKey = NotificationTemplateKeys.RoleChanged,
            CategoryKey = NotificationCategoryKeys.Security,
            Priority = NotificationPriority.Critical,
            Channels =
            [
                NotificationChannelKind.InApp,
                NotificationChannelKind.Push,
                NotificationChannelKind.Email
            ],

            // A role given and taken back within the hour is two changes, and the member reads both.
            DeduplicationWindow = TimeSpan.Zero
        };

        // Signing in was paused after repeated wrong passwords (7 Dec 2026). Critical in the
        // mandatory category, like the other notices about somebody acting on an account: the member
        // who most needs it is the one whose password is being guessed, and they did not ask for it.
        yield return new NotificationRuleSeed
        {
            Key = "security.sign-in.paused",
            EventName = typeof(UserSignInPausedIntegrationEvent).FullName!,
            Audience = "member",
            TemplateKey = NotificationTemplateKeys.SignInPaused,
            CategoryKey = NotificationCategoryKeys.Security,
            Priority = NotificationPriority.Critical,
            Channels =
            [
                NotificationChannelKind.InApp,
                NotificationChannelKind.Push,
                NotificationChannelKind.Email
            ],

            // A day, and the window is the point. Whoever is guessing can start a new lockout every
            // fifteen minutes; without one that is ninety-six emails a day to the member, and as many
            // spent from the sending quota the recovery codes share. The first notice tells the
            // member everything the next ninety-five would.
            DeduplicationWindow = TimeSpan.FromHours(24)
        };
    }
}
