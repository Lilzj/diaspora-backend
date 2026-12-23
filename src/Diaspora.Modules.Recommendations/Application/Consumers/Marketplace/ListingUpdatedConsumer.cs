using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Marketplace;

/// <summary>
/// A listing was edited. One that people can no longer find leaves the feed: staff hid it, or its seller closed
/// it. For one that they can, its card is rewritten as the listing is now.
/// <para>
/// <see cref="ListingPublishedConsumer"/> adds a listing and brings it back. An edit does neither, and does not
/// make it look new.
/// </para>
/// </summary>
public sealed class ListingUpdatedConsumer : RecommendationEventConsumer<ListingUpdatedIntegrationEvent>
{
    public ListingUpdatedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.Marketplace;

    protected override Task HandleAsync(
        ListingUpdatedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (!integrationEvent.IsListedPublicly)
        {
            return Projector.WithdrawAsync(
                RecommendationTargetType.MarketplaceListing, integrationEvent.ListingId, cancellationToken);
        }

        // A message from before 24 Dec 2026 says nothing of the card.
        return integrationEvent.Title is not { } title
            ? Task.CompletedTask
            : Projector.RewriteAsync(
                RecommendationTargetType.MarketplaceListing,
                integrationEvent.ListingId,
                new CandidateCard
                {
                    Title = title,
                    Summary = integrationEvent.Summary,
                    Slug = integrationEvent.Slug,
                    MediaReference = integrationEvent.CoverMediaId?.ToString(),
                    CategoryKey = integrationEvent.CategoryKey,
                    CountryCode = integrationEvent.CountryCode,
                    RegionName = integrationEvent.RegionName,
                    CityName = integrationEvent.CityName,
                    ExpiresAt = integrationEvent.ExpiresAt
                },
                cancellationToken);
    }
}
