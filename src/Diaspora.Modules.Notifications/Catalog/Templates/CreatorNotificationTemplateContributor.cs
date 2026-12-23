using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Templates;

namespace Diaspora.Modules.Notifications.Catalog.Templates;

/// <summary>
/// What a creator reads about their application to be a verified creator. The owner chose these words on
/// 23 Dec 2026.
/// <para>
/// Three things they are careful about. None suggests applying before an approval has ended, because
/// Diaspora only takes a new application once it has. None offers an appeal where there is none: a
/// refusal has one, its appeal has none, and neither has a suspension. And the reviewer's words stay out
/// of the title and the short text, which are what a locked phone shows.
/// </para>
/// </summary>
public sealed class CreatorNotificationTemplateContributor : INotificationTemplateContributor
{
    private static readonly TemplateVariableSeed EndsAt = new()
    {
        Name = "endsat", Format = TemplateVariable.DateFormat, Sample = "23 Dec 2027"
    };

    private static readonly TemplateVariableSeed RespondBy = new()
    {
        Name = "respondby", Format = TemplateVariable.DateFormat, Sample = "12 Jan 2027"
    };

    /// <summary>A whole sentence with the space after it, or nothing when the reviewer wrote nothing.</summary>
    private static readonly TemplateVariableSeed ReviewerText = new()
    {
        Name = "reviewertext", IsRequired = false, Sample = "They wrote: “Two of your guides copy another site”. "
    };

    /// <summary>The same for what a reviewer asked for.</summary>
    private static readonly TemplateVariableSeed RequestedText = new()
    {
        Name = "requestedtext", IsRequired = false, Sample = "They asked for: “One more guide in your own words”. "
    };

    public string Module => NotificationsModuleMetadata.Name;

    public IEnumerable<NotificationTemplateSeed> GetTemplates()
    {
        yield return Message(
            NotificationTemplateKeys.CreatorVerificationApproved,
            "A creator's application was approved.",
            title: "You are a verified creator",
            body: "Your application was approved, and you are a verified creator until {endsat}. {reviewertext}"
                + "Your profile now shows the verified badge, which some grants ask for.",
            shortBody: "Your application was approved.",
            [EndsAt, ReviewerText]);

        yield return Message(
            NotificationTemplateKeys.CreatorVerificationRefused,
            "A creator's application was refused, and they can appeal.",
            title: "Your creator application was not approved",
            body: "A reviewer did not approve your application to be a verified creator. {reviewertext}"
                + "You can appeal once, from your creator verification page.",
            shortBody: "You can appeal once.",
            [ReviewerText]);

        yield return Message(
            NotificationTemplateKeys.CreatorVerificationRefusedWithoutAppeal,
            "A creator's application was refused, and they used their one appeal in an earlier year.",
            title: "Your creator application was not approved",
            body: "A reviewer did not approve your application to be a verified creator. {reviewertext}"
                + "You have already used your one appeal, so this decision stands. You can still publish, and "
                + "your followers stay.",
            shortBody: "You can still publish, and your followers stay.",
            [ReviewerText]);

        yield return Message(
            NotificationTemplateKeys.CreatorVerificationAppealRefused,
            "A creator appealed a refusal, and it was refused again.",
            title: "Your appeal was not successful",
            body: "A reviewer looked at your appeal, and your application to be a verified creator is still not "
                + "approved. {reviewertext}You cannot appeal again, so this decision stands. You can still "
                + "publish, and your followers stay.",
            shortBody: "You can still publish, and your followers stay.",
            [ReviewerText]);

        yield return Message(
            NotificationTemplateKeys.CreatorVerificationMoreInformation,
            "A reviewer needs something more before deciding a creator's application.",
            title: "Your creator application needs something more",
            body: "A reviewer needs something more before deciding on your application. {requestedtext}"
                + "When you have it, send your application again from your creator verification page.",
            shortBody: "A reviewer has asked you for something.",
            [RequestedText]);

        yield return Message(
            NotificationTemplateKeys.CreatorVerificationMoreInformationByDate,
            "The same, with a date to answer by.",
            title: "Your creator application needs something more",
            body: "A reviewer needs something more before deciding on your application. {requestedtext}"
                + "Please send your application again by {respondby}, from your creator verification page.",
            shortBody: "Please answer by {respondby}.",
            [RequestedText, RespondBy]);

        // Fits somebody who was never verified as well: an application can be suspended before it is decided.
        yield return Message(
            NotificationTemplateKeys.CreatorVerificationSuspended,
            "A creator's verification was suspended.",
            title: "Your creator verification is suspended",
            body: "We have suspended your creator verification. {reviewertext}You are not shown as a verified "
                + "creator, and you cannot apply again while it is suspended. You can still publish, and your "
                + "followers stay.",
            shortBody: "You can still publish, and your followers stay.",
            [ReviewerText]);

        // Says nothing about automations. One that can no longer reach their followers has a message of its own.
        yield return Message(
            NotificationTemplateKeys.CreatorVerificationEnded,
            "A creator's approval ran out.",
            title: "Your creator verification has ended",
            body: "An approval lasts a year, and yours ended on {endsat}. You are no longer shown as a verified "
                + "creator. You can apply again now, from your creator verification page.",
            shortBody: "You can apply again now.",
            [EndsAt]);
    }

    private static NotificationTemplateSeed Message(
        string key,
        string description,
        string title,
        string body,
        string shortBody,
        IReadOnlyList<TemplateVariableSeed> variables) => new()
        {
            Key = key,
            CategoryKey = NotificationCategoryKeys.Trust,
            Priority = NotificationPriority.High,
            RouteTemplate = "/creator/verification",
            Description = description,
            Variables = variables,
            Localizations =
            [
                new TemplateLocalizationSeed { Language = "en", Title = title, Body = body, ShortBody = shortBody }
            ]
        };
}
