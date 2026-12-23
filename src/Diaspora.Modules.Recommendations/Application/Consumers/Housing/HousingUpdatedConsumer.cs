using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Housing;

/// <summary>
/// A home that people can no longer find leaves the feed: staff hid it, or its landlord closed it. No other edit
/// is read. <see cref="HousingPublishedConsumer"/> brings it back.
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

        return integrationEvent.IsListedPublicly
            ? Task.CompletedTask
            : Projector.WithdrawAsync(
                RecommendationTargetType.HousingListing, integrationEvent.ListingId, cancellationToken);
    }
}
