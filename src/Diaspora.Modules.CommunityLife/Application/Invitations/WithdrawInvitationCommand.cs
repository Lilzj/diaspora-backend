using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

namespace Diaspora.Modules.CommunityLife.Application.Invitations;

/// <summary>Takes back an invitation that somebody has not answered yet.</summary>
[RequirePermission(CommunityLifePermissions.MembershipManage)]
[Auditable]
public sealed record WithdrawInvitationCommand : ICommand<MembershipResponse>
{
    public required Guid MembershipId { get; init; }

    public required Guid OrganizationId { get; init; }
}
