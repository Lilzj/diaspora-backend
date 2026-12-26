using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Marketplace;

/// <summary>
/// The check on a seller was approved, or stands no longer. Everything they sell says so.
/// </summary>
public sealed class SellerVerifiedConsumer : RecommendationEventConsumer<SellerVerifiedIntegrationEvent>
{
    public SellerVerifiedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.Marketplace;

    protected override Task HandleAsync(
        SellerVerifiedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return Projector.VouchAsync(
            integrationEvent.SellerId,
            integrationEvent.IsVerified,
            integrationEvent.OccurredAt,
            cancellationToken);
    }
}
