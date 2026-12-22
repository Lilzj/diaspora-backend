using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.CommunityLife;

/// <summary>
/// An event was edited: renamed, moved to another time, or opened or closed to people.
/// <para>
/// <b>It is the only word that an event was made private or unlisted</b>, so one that not everybody can find
/// is withdrawn. One that everybody can find is only corrected: <see cref="EventPublishedConsumer"/> adds it,
/// and brings it back when it is opened again.
/// </para>
/// <para>
/// The end is corrected with the name. An event moved to an earlier day would be recommended after it was
/// over, until the day it was first meant to end.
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

        return integrationEvent.IsListedPublicly
            ? Projector.CorrectAsync(
                RecommendationTargetType.Event,
                integrationEvent.CommunityEventId,
                integrationEvent.Title,
                integrationEvent.Slug,
                integrationEvent.EndsAt,
                integrationEvent.UpdatedAt,
                cancellationToken)
            : Projector.WithdrawAsync(
                RecommendationTargetType.Event, integrationEvent.CommunityEventId, cancellationToken);
    }
}
