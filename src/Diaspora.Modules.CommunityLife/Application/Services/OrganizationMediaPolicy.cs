using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.Media.Extensibility.Access;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>
/// Whoever may read an organization's page sees its logo, its pictures, its files and the photos of its leaders.
/// </summary>
public sealed class OrganizationMediaPolicy : PageMediaPolicy
{
    private readonly IOrganizationSearch _organizations;
    private readonly CommunityLifeAuthorizationService _authorization;

    public OrganizationMediaPolicy(
        IOrganizationSearch organizations, CommunityLifeAuthorizationService authorization)
    {
        _organizations = organizations;
        _authorization = authorization;
    }

    public override MediaOwnerType OwnerType => MediaOwnerType.Organization;

    protected override async Task<bool> IsShownToCallerAsync(
        MediaAccessRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var found = await _organizations.FindManyAsync(
            [OrganizationId.From(request.OwnerId)], cancellationToken);

        return found.SingleOrDefault() is { } organization
            && Shows(organization, request.MediaId.Value)
            && await _authorization.CanReadOrganizationAsync(organization, cancellationToken);
    }

    private static bool Shows(Organization organization, Guid mediaId) =>
        organization.MediaReferences.Any(media => media.MediaId == mediaId && media.IsOnThePage)
        || organization.Leaders.Any(leader => leader.PhotoMediaId == mediaId);
}
