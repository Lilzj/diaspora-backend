using Diaspora.Domain.Identity.Erasure;
using Diaspora.Domain.Identity.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Persistence.Identity.Repositories;

/// <inheritdoc cref="IBannedContacts" />
public sealed class BannedContactRepository : IBannedContacts
{
    private readonly DiasporaDbContext _dbContext;

    public BannedContactRepository(DiasporaDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<bool> HoldsAsync(string fingerprint, DateOnly today, CancellationToken cancellationToken = default) =>
        _dbContext.Set<BannedContact>()
            .AnyAsync(contact => contact.Fingerprint == fingerprint && contact.EndsOn > today, cancellationToken);

    public Task<int> DeleteEndedAsync(DateOnly today, CancellationToken cancellationToken = default) =>
        _dbContext.Set<BannedContact>()
            .Where(contact => contact.EndsOn <= today)
            .ExecuteDeleteAsync(cancellationToken);
}
