using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.CommunityLife;

// ════════════════════════════════════════════════════════════════════════════════════════════════
// Asking to join an organization, being declined or invited, being given a bigger role, and handing one
// over — 22 Dec 2026.
//
// Each contract names the one person it is for, so none of these has to work out an audience. The
// audience says only which of a fact's messages it is.
// ════════════════════════════════════════════════════════════════════════════════════════════════

/// <summary>
/// Somebody is waiting to join, for one of the people who can answer. Whether it is the first decides
/// which rule applies: the first always sends a message, and the ones after it at most one a day.
/// </summary>
public sealed class OrganizationRequestWaitingConsumer
    : ModuleEventConsumer<OrganizationRequestWaitingIntegrationEvent>
{
    public OrganizationRequestWaitingConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "CommunityLife";

    protected override IEnumerable<NotificationTrigger> Translate(
        OrganizationRequestWaitingIntegrationEvent integrationEvent)
    {
        var values = Values();
        values["organization"] = integrationEvent.OrganizationName;
        values["organizationId"] = integrationEvent.OrganizationId;
        values["count"] = integrationEvent.WaitingCount;

        yield return Trigger(
            UserId.From(integrationEvent.RecipientUserId),
            integrationEvent.IsFirst ? "first-request" : "requests-waiting",
            integrationEvent.RequestedAt,
            values,
            subjectType: "organization",
            subjectId: integrationEvent.OrganizationId.ToString(),
            count: integrationEvent.WaitingCount)
            with
            {
                // Whoever answers at once has a first request each time. The phone rings for one an hour.
                Stream = new NotificationStream($"organization-requests:{integrationEvent.OrganizationId:N}")
            };
    }
}

/// <summary>A request was declined, for the person who asked: with the reason, when it was shared.</summary>
public sealed class OrganizationRequestDeclinedConsumer
    : ModuleEventConsumer<OrganizationRequestDeclinedIntegrationEvent>
{
    public OrganizationRequestDeclinedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "CommunityLife";

    protected override IEnumerable<NotificationTrigger> Translate(
        OrganizationRequestDeclinedIntegrationEvent integrationEvent)
    {
        // The sentence it is quoted in brings its own full stop.
        var reason = integrationEvent.Reason?.Trim().TrimEnd('.');

        var values = Values();
        values["organization"] = integrationEvent.OrganizationName;
        values["organizationId"] = integrationEvent.OrganizationId;
        values["reason"] = reason;

        yield return Trigger(
            UserId.From(integrationEvent.RecipientUserId),
            string.IsNullOrEmpty(reason) ? "applicant" : "applicant-given-reason",
            integrationEvent.DeclinedAt,
            values,
            subjectType: "organization",
            subjectId: integrationEvent.OrganizationId.ToString());
    }
}

/// <summary>An invitation, for the person invited.</summary>
public sealed class OrganizationInvitationSentConsumer
    : ModuleEventConsumer<OrganizationInvitationSentIntegrationEvent>
{
    public OrganizationInvitationSentConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "CommunityLife";

    protected override IEnumerable<NotificationTrigger> Translate(
        OrganizationInvitationSentIntegrationEvent integrationEvent)
    {
        var values = Values();
        values["organization"] = integrationEvent.OrganizationName;
        values["organizationId"] = integrationEvent.OrganizationId;
        values["role"] = OrganizationRoleWords.InASentence(integrationEvent.Role);

        yield return Trigger(
            UserId.From(integrationEvent.RecipientUserId),
            "invited",
            integrationEvent.InvitedAt,
            values,
            subjectType: "organization",
            subjectId: integrationEvent.OrganizationId.ToString());
    }
}

/// <summary>A bigger role, for the member who has it.</summary>
public sealed class OrganizationRoleRaisedConsumer
    : ModuleEventConsumer<OrganizationRoleRaisedIntegrationEvent>
{
    public OrganizationRoleRaisedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "CommunityLife";

    protected override IEnumerable<NotificationTrigger> Translate(
        OrganizationRoleRaisedIntegrationEvent integrationEvent)
    {
        var values = Values();
        values["organization"] = integrationEvent.OrganizationName;
        values["organizationId"] = integrationEvent.OrganizationId;
        values["role"] = OrganizationRoleWords.InASentence(integrationEvent.Role);

        yield return Trigger(
            UserId.From(integrationEvent.RecipientUserId),
            "promoted",
            integrationEvent.RaisedAt,
            values,
            subjectType: "organization",
            subjectId: integrationEvent.OrganizationId.ToString())
            with
            {
                // A role can be taken away and given back as often as an administrator likes.
                Stream = new NotificationStream($"organization-role:{integrationEvent.OrganizationId:N}")
            };
    }
}

/// <summary>An offer of the organization itself, for the member who was asked.</summary>
public sealed class OrganizationOwnershipOfferedConsumer
    : ModuleEventConsumer<OrganizationOwnershipOfferedIntegrationEvent>
{
    public OrganizationOwnershipOfferedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "CommunityLife";

    protected override IEnumerable<NotificationTrigger> Translate(
        OrganizationOwnershipOfferedIntegrationEvent integrationEvent)
    {
        var values = Values();
        values["organization"] = integrationEvent.OrganizationName;
        values["organizationId"] = integrationEvent.OrganizationId;
        values["expiresAt"] = integrationEvent.ExpiresAt;

        yield return Trigger(
            UserId.From(integrationEvent.RecipientUserId),
            "successor",
            integrationEvent.OfferedAt,
            values,
            subjectType: "organization",
            subjectId: integrationEvent.OrganizationId.ToString());
    }
}

/// <summary>What the member said, for the owner who asked.</summary>
public sealed class OrganizationOwnershipAnsweredConsumer
    : ModuleEventConsumer<OrganizationOwnershipAnsweredIntegrationEvent>
{
    public OrganizationOwnershipAnsweredConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "CommunityLife";

    protected override IEnumerable<NotificationTrigger> Translate(
        OrganizationOwnershipAnsweredIntegrationEvent integrationEvent)
    {
        var values = Values();
        values["organization"] = integrationEvent.OrganizationName;
        values["organizationId"] = integrationEvent.OrganizationId;

        yield return Trigger(
            UserId.From(integrationEvent.RecipientUserId),
            integrationEvent.Accepted ? "ownership-accepted" : "ownership-declined",
            integrationEvent.AnsweredAt,
            values,
            subjectType: "organization",
            subjectId: integrationEvent.OrganizationId.ToString());
    }
}

/// <summary>A role inside an organization, as a member reads it in a sentence: with its article.</summary>
internal static class OrganizationRoleWords
{
    public static string InASentence(string role) => role switch
    {
        "Member" => "a member",
        "Volunteer" => "a volunteer",
        "Moderator" => "a moderator",
        "Organizer" => "an organiser",
        "Administrator" => "an administrator",
        "Owner" => "the owner",
        _ => role
    };
}
