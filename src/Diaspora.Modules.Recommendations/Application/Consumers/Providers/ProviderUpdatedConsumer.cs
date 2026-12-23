using Diaspora.Contracts.Providers.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Providers;

/// <summary>
/// A provider was edited: its card is rewritten as the provider is now.
/// <para>
/// <b>Without a name the message says nothing of the card.</b> The provider is away, and
/// <see cref="ProviderStatusChangedConsumer"/> brings it back as it is then, or the message is from before
/// 24 Dec 2026. An edit neither adds a provider nor brings one back, and does not make it look new.
/// </para>
/// </summary>
public sealed class ProviderUpdatedConsumer : RecommendationEventConsumer<ProviderUpdatedIntegrationEvent>
{
    public ProviderUpdatedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.Providers;

    protected override Task HandleAsync(
        ProviderUpdatedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.Name is not { } name
            ? Task.CompletedTask
            : Projector.RewriteAsync(
                RecommendationTargetType.Provider,
                integrationEvent.ProviderId,
                new CandidateCard
                {
                    Title = name,
                    CategoryKey = ProviderCandidateMap.CategoryKey(
                        integrationEvent.CategoryKey, integrationEvent.CategoryId),
                    CountryCode = integrationEvent.CountryCode
                },
                cancellationToken);
    }
}
