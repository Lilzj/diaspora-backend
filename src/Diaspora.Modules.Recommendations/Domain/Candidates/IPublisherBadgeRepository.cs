namespace Diaspora.Modules.Recommendations.Domain.Candidates;

/// <summary>Whether the check on each publisher stands, and which candidates say otherwise.</summary>
public interface IPublisherBadgeRepository
{
    /// <summary>The badge of a publisher, created on first sight.</summary>
    Task<PublisherBadge> GetOrAddAsync(Guid publisherId, CancellationToken cancellationToken = default);

    /// <summary>
    /// What a publisher published that says the opposite about their check, withdrawn or not. For correcting it, so
    /// the rows are tracked.
    /// </summary>
    Task<IReadOnlyList<RecommendationCandidate>> ListContradictingAsync(
        PublisherBadge badge, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retention. Deletes the badges of publishers who have no candidate left, withdrawn ones included, once the last
    /// message about them is that old. Staged; the caller's save commits it.
    /// </summary>
    Task<int> DeleteUnusedAsync(
        DateTimeOffset saidBefore, int batchSize, CancellationToken cancellationToken = default);
}
