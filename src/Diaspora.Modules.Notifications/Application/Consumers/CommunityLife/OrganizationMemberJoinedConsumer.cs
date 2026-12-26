using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.CommunityLife;

/// <summary>
/// Somebody joined an organization.
/// <para>
/// <b>The member is told when somebody else decided it</b> (owner, 24 Dec 2026): their request was approved,
/// or they were brought back after a removal. Whoever created the organization, joined an open one or
/// accepted an invitation has just done that themselves, and nothing was approved.
/// </para>
/// <para>
/// The organization's leaders are not told, because the contract names the joiner and no one else — and a
/// body with forty thousand members notifying its committee on every join would be a fan-out this module
/// cannot bound.
/// </para>
/// </summary>
public sealed class OrganizationMemberJoinedConsumer
    : ModuleEventConsumer<OrganizationMemberJoinedIntegrationEvent>
{
    public OrganizationMemberJoinedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "CommunityLife";

    protected override IEnumerable<NotificationTrigger> Translate(
        OrganizationMemberJoinedIntegrationEvent integrationEvent)
    {
        if (!integrationEvent.WasApproved && !integrationEvent.WasRestored)
        {
            yield break;
        }

        var values = Values();

        // Events from before 24 Dec 2026 have no name. In one notice it opens the sentence, in the other not.
        values["organization"] = integrationEvent.OrganizationName
            ?? (integrationEvent.WasRestored ? "an organisation" : "An organisation");
        values["organizationId"] = integrationEvent.OrganizationId;
        values["role"] = OrganizationRoleWords.InASentence(integrationEvent.Role);

        yield return Trigger(
            UserId.From(integrationEvent.MemberUserId),
            integrationEvent.WasRestored ? "restored-member" : "member",
            integrationEvent.JoinedAt,
            values,
            subjectType: "organization",
            subjectId: integrationEvent.OrganizationId.ToString());
    }
}
