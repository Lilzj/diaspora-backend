using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Invitations;

namespace Diaspora.Modules.CommunityLife.Application.Mapping;

/// <summary>
/// An invitation link as the organization's administrators read it. Who used one is left out: from then on
/// that person is on the member list, waiting to answer.
/// </summary>
public static class InvitationLinkMapper
{
    public static InvitationLinkResponse ToResponse(
        OrganizationInvitationLink link, InvitationCode? code = null, string? createdByName = null)
    {
        ArgumentNullException.ThrowIfNull(link);

        return new InvitationLinkResponse
        {
            LinkId = link.Id.Value,
            OrganizationId = link.OrganizationId.Value,
            Label = link.Label,
            Code = code?.Value,
            CreatedAt = link.CreatedAt,
            CreatedByName = createdByName,
            ExpiresAt = link.ExpiresAt,
            CancelledAt = link.CancelledAt
        };
    }
}
