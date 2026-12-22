using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.CommunityLife.Persistence.Repositories;

/// <summary>EF Core repository for offers to hand an organization over.</summary>
public sealed class OrganizationOwnershipOfferRepository : IOrganizationOwnershipOfferRepository
{
    private readonly DiasporaDbContext _dbContext;

    public OrganizationOwnershipOfferRepository(DiasporaDbContext dbContext) => _dbContext = dbContext;

    public async Task<OrganizationOwnershipOffer?> FindLatestAsync(
        OrganizationId organizationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organizationId);

        return await _dbContext.Set<OrganizationOwnershipOffer>()
            .Where(offer => offer.OrganizationId == organizationId)
            .OrderByDescending(offer => offer.OfferedAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task AddAsync(
        OrganizationOwnershipOffer offer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(offer);

        await _dbContext.Set<OrganizationOwnershipOffer>().AddAsync(offer, cancellationToken);
    }
}
