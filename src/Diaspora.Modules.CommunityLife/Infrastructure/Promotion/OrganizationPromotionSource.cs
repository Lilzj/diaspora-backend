using Diaspora.Contracts.Financial.V1.Placements;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.CommunityLife.Infrastructure.Promotion;

/// <summary>
/// An organisation, as a promotion of it sees it (1 Jan 2027). Whoever administers it promotes it while its page is up.
/// </summary>
public sealed class OrganizationPromotionSource : IPromotableSubjectSource
{
    private readonly IOrganizationRepository _organizations;
    private readonly CommunityLifeAuthorizationService _authorization;

    public OrganizationPromotionSource(
        IOrganizationRepository organizations, CommunityLifeAuthorizationService authorization)
    {
        _organizations = organizations;
        _authorization = authorization;
    }

    public string SubjectType => PromotableSubjectTypes.Organization;

    public async Task<PromotableSubject?> DescribeAsync(
        Guid subjectId, Guid memberId, CancellationToken cancellationToken = default) =>
        await _organizations.GetAsync(OrganizationId.From(subjectId), cancellationToken) is { } organization
            ? new PromotableSubject(
                await _authorization.IsAdministeredByAsync(organization, UserId.From(memberId), cancellationToken),
                StandingOf(organization))
            : null;

    private static PromotableStanding StandingOf(Organization organization) =>
        organization.Status == OrganizationStatus.Archived ? PromotableStanding.Over
        : organization.IsDiscoverable ? PromotableStanding.Live
        : PromotableStanding.NotLive;
}
