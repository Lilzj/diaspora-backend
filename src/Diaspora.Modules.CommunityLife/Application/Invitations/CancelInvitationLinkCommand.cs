using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

namespace Diaspora.Modules.CommunityLife.Application.Invitations;

/// <summary>Ends an invitation link before anybody opens it.</summary>
[RequirePermission(CommunityLifePermissions.MembershipManage)]
[Auditable]
public sealed record CancelInvitationLinkCommand : ICommand<InvitationLinkResponse>
{
    public required Guid LinkId { get; init; }

    public required Guid OrganizationId { get; init; }
}
