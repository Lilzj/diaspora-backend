using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Guides;

/// <summary>
/// A guide that people can no longer find leaves the feed: staff hid it, or its author closed it. No other edit is
/// read. <see cref="GuidePublishedConsumer"/> brings it back.
/// </summary>
public sealed class GuideUpdatedConsumer : RecommendationEventConsumer<GuideUpdatedIntegrationEvent>
{
    public GuideUpdatedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.Guides;

    protected override Task HandleAsync(
        GuideUpdatedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.IsListedPublicly is false
            ? Projector.WithdrawAsync(RecommendationTargetType.Guide, integrationEvent.GuideId, cancellationToken)
            : Task.CompletedTask;
    }
}
