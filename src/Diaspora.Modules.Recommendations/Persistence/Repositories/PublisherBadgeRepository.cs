using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Recommendations.Persistence.Repositories;

/// <summary>EF Core repository for the badges that candidates copy.</summary>
public sealed class PublisherBadgeRepository : IPublisherBadgeRepository
{
    private readonly DiasporaDbContext _dbContext;

    public PublisherBadgeRepository(DiasporaDbContext dbContext) => _dbContext = dbContext;

    private DbSet<PublisherBadge> Badges => _dbContext.Set<PublisherBadge>();

    private DbSet<RecommendationCandidate> Candidates => _dbContext.Set<RecommendationCandidate>();

    public async Task<PublisherBadge> GetOrAddAsync(
        Guid publisherId, CancellationToken cancellationToken = default)
    {
        if (await Badges.FindAsync([publisherId], cancellationToken) is { } existing)
        {
            return existing;
        }

        var created = PublisherBadge.For(publisherId);

        Badges.Add(created);

        return created;
    }

    public async Task<IReadOnlyList<RecommendationCandidate>> ListContradictingAsync(
        PublisherBadge badge, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(badge);

        return await Candidates
            .Where(candidate => candidate.PublisherId == badge.PublisherId &&
                                candidate.IsVerified != badge.IsVerified &&
                                candidate.IsActive)
            .ToListAsync(cancellationToken);
    }

    /// <summary><c>IgnoreQueryFilters</c>, because a candidate that an earlier sweep hid can still come back.</summary>
    public async Task<int> DeleteUnusedAsync(
        DateTimeOffset saidBefore, int batchSize, CancellationToken cancellationToken = default)
    {
        var unused = await Badges
            .IgnoreQueryFilters()
            .Where(badge => badge.SaidAt < saidBefore)
            .Where(badge => !Candidates.Any(candidate => candidate.PublisherId == badge.PublisherId))
            .OrderBy(badge => badge.SaidAt)
            .Take(Math.Max(1, batchSize))
            .ToListAsync(cancellationToken);

        Badges.RemoveRange(unused);

        return unused.Count;
    }
}
