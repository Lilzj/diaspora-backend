using Diaspora.Modules.Notifications.Catalog;
using Diaspora.Modules.Notifications.Extensibility.Channels;

namespace Diaspora.Push.Firebase;

/// <summary>
/// Which of the app's Android notification channels a push arrives in.
/// <para>
/// A channel is a switch in the phone's settings. The app makes them, with the ids below, in
/// <c>src/lib/integrations/providers/push.ts</c> of <c>diaspora-app</c>, and from then on only the member can
/// change what one does. The owner chose on 23 Dec 2026 which kinds of notification share a channel.
/// </para>
/// <para>
/// A push that names a channel the phone does not have is still shown, under a switch that is not its own:
/// "General" while the app is closed, and one called "Miscellaneous" while it is open. So the app goes out
/// first when a channel is added.
/// </para>
/// </summary>
internal static class AndroidNotificationChannels
{
    private const string General = "default";
    private const string Messages = "messages";
    private const string Account = "account";
    private const string Billing = "billing";
    private const string Listings = "listings";
    private const string Community = "community";
    private const string Daily = "digest";

    /// <summary>The rest arrive in "General", and so does a category that is added without a line here.</summary>
    private static readonly Dictionary<string, string> ByCategory = new(StringComparer.OrdinalIgnoreCase)
    {
        // Conversations declares this one, and this project does not know that module.
        ["messages"] = Messages,

        [NotificationCategoryKeys.Security] = Account,
        [NotificationCategoryKeys.Moderation] = Account,
        [NotificationCategoryKeys.Trust] = Account,

        [NotificationCategoryKeys.Billing] = Billing,

        [NotificationCategoryKeys.Jobs] = Listings,
        [NotificationCategoryKeys.Housing] = Listings,
        [NotificationCategoryKeys.Marketplace] = Listings,

        [NotificationCategoryKeys.Community] = Community,
        [NotificationCategoryKeys.Organizations] = Community,
        [NotificationCategoryKeys.Events] = Community
    };

    public static string For(PushMessage push) =>
        push.IsDigest ? Daily : ByCategory.GetValueOrDefault(push.CategoryKey, General);
}
