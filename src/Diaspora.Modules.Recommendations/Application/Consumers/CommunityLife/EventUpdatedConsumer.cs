using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.CommunityLife;

/// <summary>
/// An event was edited: renamed, moved to another time or place, or opened or closed to people.
/// <para>
/// <b>It is the only word that an event was made private or unlisted</b>, so one that not everybody can find
/// is withdrawn. For one that everybody can find, only its card is rewritten as the event is now:
/// <see cref="EventPublishedConsumer"/> adds it, and brings it back when it is opened again.
/// </para>
/// <para>
/// The end is part of the card. An event moved to an earlier day would be recommended after it was over, until
/// the day it was first meant to end.
/// </para>
/// <para>
/// A message from before 24 Dec 2026 has no category. It says what the event is called and when it ends, and
/// only that is corrected.
/// </para>
/// </summary>
public sealed class EventUpdatedConsumer
    : RecommendationEventConsumer<EventUpdatedIntegrationEvent>
{
    public EventUpdatedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.CommunityLife;

    protected override Task HandleAsync(
        EventUpdatedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (!integrationEvent.IsListedPublicly)
        {
            return Projector.WithdrawAsync(
                RecommendationTargetType.Event, integrationEvent.CommunityEventId, cancellationToken);
        }

        return integrationEvent.CategoryKey is not { } categoryKey
            ? Projector.CorrectAsync(
                RecommendationTargetType.Event,
                integrationEvent.CommunityEventId,
                title: integrationEvent.Title,
                slug: integrationEvent.Slug,
                expiresAt: integrationEvent.EndsAt,
                cancellationToken: cancellationToken)
            : Projector.RewriteAsync(
                RecommendationTargetType.Event,
                integrationEvent.CommunityEventId,
                new CandidateCard
                {
                    Title = integrationEvent.Title,
                    Summary = integrationEvent.Summary,
                    Slug = integrationEvent.Slug,
                    MediaReference = integrationEvent.CoverMediaId?.ToString(),
                    CategoryKey = categoryKey,
                    CountryCode = integrationEvent.CountryCode,
                    RegionName = integrationEvent.RegionName,
                    CityName = integrationEvent.CityName,
                    NeighborhoodName = integrationEvent.NeighborhoodName,
                    ExpiresAt = integrationEvent.EndsAt
                },
                cancellationToken);
    }
}
