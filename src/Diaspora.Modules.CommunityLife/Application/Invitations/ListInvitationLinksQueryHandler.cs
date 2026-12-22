using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Mapping;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Invitations;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Invitations;

/// <summary>
/// The invitation links of an organization that somebody could still open, so that an administrator can see
/// what is out there and cancel what should not be. Its administrators only, whoever made the link.
/// </summary>
public sealed class ListInvitationLinksQueryHandler
    : IQueryHandler<ListInvitationLinksQuery, InvitationLinkListResponse>
{
    private readonly IOrganizationInvitationLinkRepository _links;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IMemberProfileService _members;
    private readonly IClock _clock;

    public ListInvitationLinksQueryHandler(
        IOrganizationInvitationLinkRepository links,
        CommunityLifeAuthorizationService authorization,
        IMemberProfileService members,
        IClock clock)
    {
        _links = links;
        _authorization = authorization;
        _members = members;
        _clock = clock;
    }

    public async Task<Result<InvitationLinkListResponse>> Handle(
        ListInvitationLinksQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var organizationId = OrganizationId.From(query.OrganizationId);

        var caller = await _authorization.RequireRoleAsync(
            organizationId, MembershipRole.Administrator, cancellationToken);

        if (caller.IsFailure)
        {
            return Result.Failure<InvitationLinkListResponse>(caller.Error);
        }

        var links = await _links.ListOpenAsync(organizationId, _clock.UtcNow, cancellationToken);

        var makers = await _members.ResolveAsync(
            [.. links.Select(link => link.CreatedByUserId).Distinct()], cancellationToken);

        return Result.Success(new InvitationLinkListResponse
        {
            Items =
            [
                .. links.Select(link => InvitationLinkMapper.ToResponse(
                    link,
                    createdByName: makers.GetValueOrDefault(link.CreatedByUserId.Value)?.DisplayName))
            ]
        });
    }
}
