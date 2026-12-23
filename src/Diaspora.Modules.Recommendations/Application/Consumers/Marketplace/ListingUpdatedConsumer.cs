using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Marketplace;

/// <summary>
/// A listing that people can no longer find leaves the feed: staff hid it, or its seller closed it. No other edit
/// is read. <see cref="ListingPublishedConsumer"/> brings it back.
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

        return integrationEvent.IsListedPublicly
            ? Task.CompletedTask
            : Projector.WithdrawAsync(
                RecommendationTargetType.MarketplaceListing, integrationEvent.ListingId, cancellationToken);
    }
}
