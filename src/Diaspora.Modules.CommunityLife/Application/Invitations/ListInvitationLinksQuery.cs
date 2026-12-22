using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

namespace Diaspora.Modules.CommunityLife.Application.Invitations;

/// <summary>The invitation links of an organization that somebody could still open.</summary>
[RequirePermission(CommunityLifePermissions.MembershipManage)]
public sealed record ListInvitationLinksQuery : IQuery<InvitationLinkListResponse>
{
    public required Guid OrganizationId { get; init; }
}
