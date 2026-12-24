using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Housing;

/// <summary>
/// A home was edited. One that people can no longer find leaves the feed: staff hid it, or its landlord closed
/// it. For one that they can, its card is rewritten as the home is now.
/// <para>
/// <see cref="HousingPublishedConsumer"/> adds a home and brings it back. An edit does neither, and does not make
/// it look new.
/// </para>
/// </summary>
public sealed class HousingUpdatedConsumer : RecommendationEventConsumer<HousingUpdatedIntegrationEvent>
{
    public HousingUpdatedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.Housing;

    protected override Task HandleAsync(
        HousingUpdatedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (!integrationEvent.IsListedPublicly)
        {
            return Projector.WithdrawAsync(
                RecommendationTargetType.HousingListing, integrationEvent.ListingId, cancellationToken);
        }

        // A message from before 24 Dec 2026 says nothing of the card.
        return integrationEvent.Title is not { } title
            ? Task.CompletedTask
            : Projector.RewriteAsync(
                RecommendationTargetType.HousingListing,
                integrationEvent.ListingId,
                new CandidateCard
                {
                    Title = title,
                    Summary = integrationEvent.Summary,
                    Slug = integrationEvent.Slug,
                    MediaReference = integrationEvent.CoverMediaId?.ToString(),
                    CategoryKey = integrationEvent.AccommodationTypeKey,
                    CountryCode = integrationEvent.CountryCode,
                    RegionName = integrationEvent.RegionName,
                    CityName = integrationEvent.CityName,
                    NeighborhoodName = integrationEvent.NeighborhoodName
                },
                cancellationToken);
    }
}
