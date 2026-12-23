using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Guides;

/// <summary>
/// A guide was edited. One that people can no longer find leaves the feed: staff hid it, or its author closed it.
/// For one that they can, its card is rewritten as the guide is now.
/// <para>
/// <see cref="GuidePublishedConsumer"/> adds a guide and brings it back. An edit does neither, and does not make it
/// look new. <see cref="GuideCategoryChangedConsumer"/> and <see cref="GuideLanguageChangedConsumer"/> hear the two
/// changes that Guides announces on their own.
/// </para>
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

        if (integrationEvent.IsListedPublicly is false)
        {
            return Projector.WithdrawAsync(
                RecommendationTargetType.Guide, integrationEvent.GuideId, cancellationToken);
        }

        // A message from before 24 Dec 2026 says nothing of the card.
        return integrationEvent.Title is not { } title
            ? Task.CompletedTask
            : Projector.RewriteAsync(
                RecommendationTargetType.Guide,
                integrationEvent.GuideId,
                new CandidateCard
                {
                    Title = title,
                    Summary = integrationEvent.Summary,
                    Slug = integrationEvent.Slug,
                    CategoryKey = integrationEvent.CategoryKey,
                    LanguageCode = integrationEvent.Language,
                    CountryCode = integrationEvent.CountryCode,
                    RegionName = integrationEvent.RegionName,
                    CityName = integrationEvent.CityName
                },
                cancellationToken);
    }
}
