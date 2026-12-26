using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.CommunityLife;

/// <summary>
/// An event is shown with another picture now, or with none. The rest of its card stays as it is:
/// <see cref="EventUpdatedConsumer"/> rewrites that.
/// </summary>
public sealed class EventCoverChangedConsumer
    : RecommendationEventConsumer<EventCoverChangedIntegrationEvent>
{
    public EventCoverChangedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.CommunityLife;

    protected override Task HandleAsync(
        EventCoverChangedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return Projector.ChangePictureAsync(
            RecommendationTargetType.Event,
            integrationEvent.CommunityEventId,
            integrationEvent.CoverMediaId?.ToString(),
            cancellationToken);
    }
}
