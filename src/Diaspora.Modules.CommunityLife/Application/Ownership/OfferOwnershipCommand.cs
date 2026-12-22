using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Contracts.V1.Requests;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

namespace Diaspora.Modules.CommunityLife.Application.Ownership;

/// <summary>An owner asks a member to take the organization over.</summary>
[RequirePermission(CommunityLifePermissions.MembershipManage)]
[Transactional(Reason = "An offer that ran out is closed before the next one is made.")]
[Auditable]
public sealed record OfferOwnershipCommand : ICommand<OwnershipOfferResponse>
{
    public required Guid OrganizationId { get; init; }

    public required OfferOwnershipRequest Request { get; init; }
}
