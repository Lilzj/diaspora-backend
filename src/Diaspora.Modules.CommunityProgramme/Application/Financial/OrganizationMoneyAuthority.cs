using Diaspora.Modules.CommunityLife.Integration;
using Diaspora.Modules.CommunityProgramme.Domain.Capabilities;
using Diaspora.Modules.Financial.Extensibility.Organizations;

namespace Diaspora.Modules.CommunityProgramme.Application.Financial;

/// <summary>
/// Who may see an organization's money, and who may take it out (1 Jan 2027).
/// <para>
/// <b>Seeing it is the capability that there already was</b>, <see cref="OrganizationCapability.ViewFinancials"/>, which
/// administrators and owners have. Taking it out is for an owner: an administrator can be appointed by another one, and an
/// owner only by an owner.
/// </para>
/// <para>
/// Read from the directory and not from the caller's own capabilities, because it is also asked when nobody is signed in.
/// </para>
/// </summary>
public sealed class OrganizationMoneyAuthority : IOrganizationMoneyAuthority
{
    private const string Owner = "Owner";
    private const string Suspended = "Suspended";

    private readonly IOrganizationDirectory _organizations;

    public OrganizationMoneyAuthority(IOrganizationDirectory organizations) => _organizations = organizations;

    public async Task<OrganizationMoneyRights?> FindAsync(
        Guid organizationId, Guid userId, CancellationToken cancellationToken = default)
    {
        var membership = await _organizations.FindMembershipAsync(organizationId, userId, cancellationToken);

        if (!OrganizationCapabilityMap.For(organizationId, membership?.Role).Grants(OrganizationCapability.ViewFinancials)
            || await _organizations.FindAsync(organizationId, cancellationToken) is not { } organization)
        {
            return null;
        }

        return new OrganizationMoneyRights(
            organization.Name,
            MayTakeOut: membership!.Role == Owner,
            IsSuspended: organization.EventsBlockedBy == Suspended);
    }

    public Task<IReadOnlyList<Guid>> FindPeopleAsync(
        Guid organizationId, CancellationToken cancellationToken = default) =>
        _organizations.FindPeopleWhoRunAsync(organizationId, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(
        IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organizationIds);

        return organizationIds.Count == 0
            ? new Dictionary<Guid, string>()
            : (await _organizations.FindManyAsync(organizationIds, cancellationToken))
                .ToDictionary(organization => organization.Key, organization => organization.Value.Name);
    }
}
