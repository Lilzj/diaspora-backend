using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Contracts.V1.Requests;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

namespace Diaspora.Modules.CommunityLife.Application.Invitations;

/// <summary>
/// Opens an invitation link, which gives whoever opened it an invitation of their own to answer.
/// </summary>
[RequirePermission(CommunityLifePermissions.MembershipJoin)]
[Auditable]
public sealed record OpenInvitationLinkCommand : ICommand<MembershipResponse>
{
    public required OpenInvitationLinkRequest Request { get; init; }
}
