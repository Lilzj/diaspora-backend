using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Invitations;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Persistence;
using Diaspora.Persistence.Querying;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.CommunityLife.Persistence.Repositories;

/// <summary>EF Core repository for invitation links.</summary>
public sealed class OrganizationInvitationLinkRepository : IOrganizationInvitationLinkRepository
{
    private readonly DiasporaDbContext _dbContext;

    public OrganizationInvitationLinkRepository(DiasporaDbContext dbContext) => _dbContext = dbContext;

    private DbSet<OrganizationInvitationLink> Links => _dbContext.Set<OrganizationInvitationLink>();

    private DbSet<OrganizationMembership> Memberships => _dbContext.Set<OrganizationMembership>();

    public async Task<OrganizationInvitationLink?> GetAsync(
        OrganizationInvitationLinkId id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(id);

        return await Links.FirstOrDefaultAsync(link => link.Id == id, cancellationToken);
    }

    public async Task<OrganizationInvitationLink?> FindByCodeAsync(
        InvitationCode code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);

        var hash = code.Hash;

        return await Links.FirstOrDefaultAsync(link => link.CodeHash == hash, cancellationToken);
    }

    public async Task<UserId?> FindWhoWasFirstAsync(
        OrganizationInvitationLinkId id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(id);

        var refused = _dbContext.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        refused.ForEach(entry => entry.State = EntityState.Detached);

        return await Links
            .AsNoTracking()
            .Where(link => link.Id == id)
            .Select(link => link.UsedByUserId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<OrganizationInvitationLink>> ListOpenAsync(
        OrganizationId organizationId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organizationId);

        var runsIt = StoredEnum.AtLeast(MembershipRole.Administrator);

        return await Links
            .AsNoTracking()
            .Where(link => link.OrganizationId == organizationId
                && link.UsedAt == null
                && link.CancelledAt == null
                && link.ExpiresAt > now

                // A link opens nothing once whoever made it stops running the organization, so it is not
                // listed as if it did.
                && Memberships.Any(membership => membership.OrganizationId == link.OrganizationId
                    && membership.MemberUserId == link.CreatedByUserId
                    && membership.Status == MembershipStatus.Active
                    && runsIt.Contains(membership.Role)))
            .OrderByDescending(link => link.CreatedAt)
            .ThenBy(link => link.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<int> CountInvitedSinceAsync(
        OrganizationId organizationId, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organizationId);

        var links = await Links
            .AsNoTracking()
            .CountAsync(
                link => link.OrganizationId == organizationId && link.CreatedAt >= since,
                cancellationToken);

        // From the history, which keeps every invitation. The membership itself says only how it began.
        var byName = await Memberships
            .AsNoTracking()
            .CountAsync(
                membership => membership.OrganizationId == organizationId
                    && membership.History.Any(entry => entry.Status == MembershipStatus.Invited
                        && entry.OccurredAt >= since)
                    && !Links.Any(link => link.OrganizationId == organizationId
                        && link.UsedByUserId == membership.MemberUserId
                        && link.UsedAt >= since),
                cancellationToken);

        return links + byName;
    }

    public async Task AddAsync(
        OrganizationInvitationLink link, CancellationToken cancellationToken = default) =>
        await Links.AddAsync(link, cancellationToken);

    public void Update(OrganizationInvitationLink link) => Links.Update(link);

    /// <summary>
    /// A bounded read and then <c>RemoveRange</c>, never <c>ExecuteDeleteAsync</c>, which the platform's
    /// persistence rule refuses from a module.
    /// </summary>
    public async Task<int> RemoveEndedAsync(
        DateTimeOffset before, int batchSize, CancellationToken cancellationToken = default)
    {
        // Used or cancelled, a link still has a day it would have run out, and that is at most a week later.
        // So one date is enough to find the dead ones by.
        var ended = await Links
            .Where(link => link.ExpiresAt < before)
            .OrderBy(link => link.ExpiresAt)
            .Take(Math.Clamp(batchSize, 1, 1_000))
            .ToListAsync(cancellationToken);

        Links.RemoveRange(ended);

        return ended.Count;
    }
}
