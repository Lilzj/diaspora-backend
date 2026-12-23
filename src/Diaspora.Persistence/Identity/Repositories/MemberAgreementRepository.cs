using Diaspora.Domain.Identity.Agreements;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Persistence.Identity.Repositories;

/// <inheritdoc cref="IMemberAgreementRepository" />
public sealed class MemberAgreementRepository : IMemberAgreementRepository
{
    private readonly DiasporaDbContext _dbContext;

    public MemberAgreementRepository(DiasporaDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    private DbSet<MemberAgreement> Agreements => _dbContext.Set<MemberAgreement>();

    public async Task AddAsync(MemberAgreement agreement, CancellationToken cancellationToken = default) =>
        await Agreements.AddAsync(agreement, cancellationToken);

    public async Task<IReadOnlyList<MemberAgreement>> ListByUserAsync(
        UserId userId, CancellationToken cancellationToken = default) =>
        await LatestFirst(Agreements, userId).ToListAsync(cancellationToken);

    public void Forget(MemberAgreement agreement) => _dbContext.Entry(agreement).State = EntityState.Detached;

    /// <summary>
    /// One member's records, the latest first. Two texts agreed to in one press have one time between them, and
    /// the Terms then come before the Privacy Policy, as they do wherever the texts are listed.
    /// </summary>
    internal static IQueryable<MemberAgreement> LatestFirst(DbSet<MemberAgreement> agreements, UserId userId) =>
        agreements
            .AsNoTracking()
            .Where(agreement => agreement.UserId == userId)
            .OrderByDescending(agreement => agreement.AgreedAt)
            .ThenByDescending(agreement => agreement.Document);
}
