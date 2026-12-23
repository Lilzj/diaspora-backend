using System.Text.RegularExpressions;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Trust;

/// <summary>
/// Trust approved a verification.
/// <para>
/// <b>The message members most want and the one this module must be most careful with.</b> Trust
/// owns whether somebody is verified; this consumer owns nothing but the sentence about it, and the
/// only fields it reads are the ones the published contract carries.
/// </para>
/// <para>
/// <b>Not every approval is about the member (23 Dec 2026).</b> A phone number they confirmed and a company they run
/// arrive here too, and each used to say that their account could now do more. Trust says which checks verify the
/// person, and only those say that the member is verified.
/// </para>
/// <para>
/// Approving part of a check gives the member nothing yet, so it has a message of its own: that part was
/// confirmed, and what is missing. Telling them "approved" would send them to a door that is still shut.
/// </para>
/// </summary>
public sealed partial class VerificationApprovedConsumer
    : ModuleEventConsumer<VerificationApprovedIntegrationEvent>
{
    public VerificationApprovedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "Trust";

    protected override IEnumerable<NotificationTrigger> Translate(
        VerificationApprovedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var values = Values();
        values["verificationType"] = InWords(integrationEvent.VerificationType);

        if (integrationEvent.Partial)
        {
            values["detailstext"] = string.IsNullOrWhiteSpace(integrationEvent.Details)
                ? string.Empty
                : integrationEvent.Details.Trim().TrimEnd('.') + ". ";
        }

        yield return Trigger(
            UserId.From(integrationEvent.UserId),
            AudienceOf(integrationEvent),
            integrationEvent.ApprovedAt,
            values,
            subjectType: "verification",
            subjectId: integrationEvent.VerificationId.ToString());
    }

    private static string AudienceOf(VerificationApprovedIntegrationEvent approval) => approval switch
    {
        { Partial: true } => "member-in-part",
        { VerificationType: "Phone" } => "member-phone",
        { VerificationType: "Email" } => "member-email",
        { VerifiesMember: true } => "member-verified",

        // Something they run or do, or an approval from before Trust said which of them verify the person.
        _ => "member"
    };

    /// <summary>
    /// A kind of check, as a sentence names it. Trust sends its own name for it, such as "CommunityGuide", and one
    /// that it adds later becomes words in the same way.
    /// </summary>
    private static string InWords(string kind) => kind switch
    {
        "Diaspora" => kind,

        // What the app's Trust Centre calls it.
        "Country" => "country residency",
        "Organization" => "organisation",
        _ => Capital().Replace(kind, " $0").TrimStart().ToLowerInvariant()
    };

    [GeneratedRegex("[A-Z]")]
    private static partial Regex Capital();
}
