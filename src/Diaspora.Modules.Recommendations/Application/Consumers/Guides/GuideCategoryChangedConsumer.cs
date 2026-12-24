using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Guides;

/// <summary>
/// A guide was filed under another category, which Guides does not announce as an edit. Members are shown guides by
/// what they are interested in, so it goes on being shown to the right ones.
/// </summary>
public sealed class GuideCategoryChangedConsumer
    : RecommendationEventConsumer<GuideCategoryChangedIntegrationEvent>
{
    public GuideCategoryChangedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.Guides;

    protected override Task HandleAsync(
        GuideCategoryChangedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return Projector.CorrectAsync(
            RecommendationTargetType.Guide,
            integrationEvent.GuideId,
            categoryKey: integrationEvent.CurrentCategoryKey,
            cancellationToken: cancellationToken);
    }
}
