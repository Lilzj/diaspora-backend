using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Guides;

/// <summary>
/// A guide is in another language now, which Guides does not announce as an edit. Without this, it goes on being
/// suggested to people who read the language it was in.
/// </summary>
public sealed class GuideLanguageChangedConsumer
    : RecommendationEventConsumer<GuideLanguageChangedIntegrationEvent>
{
    public GuideLanguageChangedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.Guides;

    protected override Task HandleAsync(
        GuideLanguageChangedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return Projector.CorrectAsync(
            RecommendationTargetType.Guide,
            integrationEvent.GuideId,
            languageCode: integrationEvent.CurrentLanguage,
            cancellationToken: cancellationToken);
    }
}
