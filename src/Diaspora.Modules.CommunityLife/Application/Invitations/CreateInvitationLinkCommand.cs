using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Contracts.V1.Requests;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

namespace Diaspora.Modules.CommunityLife.Application.Invitations;

/// <summary>Makes a private link that invites one person into an organization.</summary>
[RequirePermission(CommunityLifePermissions.MembershipManage)]
[Auditable]
public sealed record CreateInvitationLinkCommand : ICommand<InvitationLinkResponse>
{
    public required Guid OrganizationId { get; init; }

    public required CreateInvitationLinkRequest Request { get; init; }
}
