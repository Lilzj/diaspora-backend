using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

namespace Diaspora.Modules.CommunityLife.Application.Memberships;

/// <summary>Brings back somebody who was removed from an organization.</summary>
[RequirePermission(CommunityLifePermissions.MembershipManage)]
[Auditable]
public sealed record RestoreMemberCommand : ICommand<MembershipResponse>
{
    public required Guid OrganizationId { get; init; }

    public required Guid MembershipId { get; init; }
}
