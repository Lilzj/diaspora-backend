using Diaspora.Domain.Identity.Erasure;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Persistence.Identity.Repositories;

/// <inheritdoc cref="IErasureFollowUps" />
public sealed class ErasureFollowUpRepository : IErasureFollowUps
{
    private readonly DiasporaDbContext _dbContext;

    public ErasureFollowUpRepository(DiasporaDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    private DbSet<ErasureFollowUp> FollowUps => _dbContext.Set<ErasureFollowUp>();

    public async Task<IReadOnlyList<ErasureFollowUp>> ListDueAsync(
        DateTimeOffset now, int limit, CancellationToken cancellationToken = default) =>
        await FollowUps
            .AsNoTracking()
            .Where(followUp => followUp.DueAt <= now)
            .OrderBy(followUp => followUp.DueAt)
            .Take(limit)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ErasureFollowUp>> ListForAccountAsync(
        UserId userId, CancellationToken cancellationToken = default) =>
        await FollowUps
            .Where(followUp => followUp.UserId == userId)
            .ToListAsync(cancellationToken);

    public void Add(ErasureFollowUp followUp) => FollowUps.Add(followUp);

    public void Remove(ErasureFollowUp followUp) => FollowUps.Remove(followUp);
}
