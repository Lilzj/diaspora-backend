using Diaspora.Modules.CommunityLife.Domain.Identifiers;

namespace Diaspora.Modules.CommunityLife.Domain.Memberships;

/// <summary>How the module reads and writes offers to hand an organization over.</summary>
public interface IOrganizationOwnershipOfferRepository
{
    /// <summary>
    /// The last offer an organization's owners made, whatever came of it, or null when they never made one.
    /// <para>
    /// If any offer is open it is this one, because none can be made while another is.
    /// </para>
    /// </summary>
    Task<OrganizationOwnershipOffer?> FindLatestAsync(
        OrganizationId organizationId, CancellationToken cancellationToken = default);

    Task AddAsync(OrganizationOwnershipOffer offer, CancellationToken cancellationToken = default);
}
