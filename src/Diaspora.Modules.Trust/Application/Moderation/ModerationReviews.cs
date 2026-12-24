using Diaspora.Contracts.Moderation.V1;
using Diaspora.Modules.Trust.Persistence;

namespace Diaspora.Modules.Trust.Application.Moderation;

/// <summary><see cref="IModerationReviews"/> from the queue staff work from (23 Dec 2026).</summary>
public sealed class ModerationReviews : IModerationReviews
{
    private readonly IModerationItemRepository _cases;

    public ModerationReviews(IModerationItemRepository cases) => _cases = cases;

    public async Task<IReadOnlySet<Guid>> StillOpenAsync(
        string contentType, IReadOnlyCollection<Guid> contentIds, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentNullException.ThrowIfNull(contentIds);

        if (contentIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        // A case holds the identifier as text, in the spelling it was opened with: ModerationItem.OpenForReports.
        var queued = await _cases.ListQueuedContentAsync(
            contentType, [.. contentIds.Select(id => id.ToString())], cancellationToken);

        return queued.Select(Guid.Parse).ToHashSet();
    }
}
