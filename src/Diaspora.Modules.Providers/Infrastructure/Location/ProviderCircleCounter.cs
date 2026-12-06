using Diaspora.Modules.Location.Extensibility;
using Diaspora.Modules.Providers.Domain.Enums;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.SharedKernel.Geography;

namespace Diaspora.Modules.Providers.Infrastructure.Location;

/// <summary>
/// Tells the area page how many services are pinned within a circle around a point.
/// <para>
/// <b>Why it exists (6 Dec 2026).</b> The map's town totals already counted providers, through
/// <see cref="ProviderResourceCounter"/>, so a member zoomed out over Mauritius saw an orange
/// "services" total. Tapping it opens the area page for the circle around that total, and the area
/// page counts through this seam instead. Providers had no counter here, so the page a services
/// total opened could not count a single service.
/// </para>
/// <para>
/// The same providers the map's totals count: active, public, at their own location's pin. A
/// remote provider, or one that never set a pin, is not within anything, and service areas do not
/// widen the circle.
/// </para>
/// </summary>
public sealed class ProviderCircleCounter : ICircleResourceCounter
{
    private readonly IProviderStatistics _providers;

    public ProviderCircleCounter(IProviderStatistics providers) => _providers = providers;

    public string ResourceType => ProviderResourceCounter.Key;

    public async Task<CircleCount> CountWithinAsync(
        CircleArea circle, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(circle);

        // The rectangle around the circle narrows over the indexed coordinate columns; the circle
        // itself is applied below, because a rectangle's corners are outside it.
        var candidates = await _providers.QueryNearestCandidatesAsync(
            new ProviderQueryFilter
            {
                Statuses = [ProviderStatus.Active],
                AllowedVisibility = [ProviderVisibilityLevel.Public],
                MinLatitude = circle.South,
                MaxLatitude = circle.North,
                MinLongitude = circle.West,
                MaxLongitude = circle.East,
                IncludeRemoteProviders = false,
                MatchServiceAreas = false
            },
            CircleCount.MaximumRowsRead,
            cancellationToken);

        var inside = candidates.Count(candidate => circle.Contains(candidate.Latitude, candidate.Longitude));

        return CircleCount.Of(inside, candidates.Count);
    }
}
