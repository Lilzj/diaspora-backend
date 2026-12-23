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
/// Approving part of a check gives the member nothing yet, so it has a message of its own: that part was
/// confirmed, and what is missing. Telling them "approved" would send them to a door that is still shut.
/// </para>
/// </summary>
public sealed class VerificationApprovedConsumer
    : ModuleEventConsumer<VerificationApprovedIntegrationEvent>
{
    public VerificationApprovedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "Trust";

    protected override IEnumerable<NotificationTrigger> Translate(
        VerificationApprovedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var values = Values();
        values["verificationType"] = integrationEvent.VerificationType;

        if (integrationEvent.Partial)
        {
            values["detailstext"] = string.IsNullOrWhiteSpace(integrationEvent.Details)
                ? string.Empty
                : integrationEvent.Details.Trim().TrimEnd('.') + ". ";
        }
        else
        {
            values["targetCountry"] = integrationEvent.TargetCountry ?? string.Empty;
            values["approvedAt"] = integrationEvent.ApprovedAt;
        }

        yield return Trigger(
            UserId.From(integrationEvent.UserId),
            integrationEvent.Partial ? "member-in-part" : "member",
            integrationEvent.ApprovedAt,
            values,
            subjectType: "verification",
            subjectId: integrationEvent.VerificationId.ToString());
    }
}
