using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Housing;

/// <summary>
/// An archived home leaves the feed (22 Dec 2026; only a let or a deleted one did). Only its landlord and whoever
/// dealt with it can open it, so suggesting it sent everybody else to a page that is not there.
/// </summary>
public sealed class HousingArchivedConsumer : RecommendationEventConsumer<HousingArchivedIntegrationEvent>
{
    public HousingArchivedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.Housing;

    protected override Task HandleAsync(
        HousingArchivedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return Projector.WithdrawAsync(
            RecommendationTargetType.HousingListing, integrationEvent.ListingId, cancellationToken);
    }
}
