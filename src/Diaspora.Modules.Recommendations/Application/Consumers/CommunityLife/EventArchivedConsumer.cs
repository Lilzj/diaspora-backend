using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.CommunityLife;

/// <summary>
/// An event left discovery: archived, deleted, taken back to a draft, or hidden or suspended by a moderator.
/// Recommendations keeps its own copy of the name and summary, so it has to be told to stop showing them.
/// <para>
/// Publishing it again, or lifting the hide or the suspension, brings it back through
/// <see cref="EventPublishedConsumer"/>.
/// </para>
/// </summary>
public sealed class EventArchivedConsumer
    : RecommendationEventConsumer<EventArchivedIntegrationEvent>
{
    public EventArchivedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.CommunityLife;

    protected override Task HandleAsync(
        EventArchivedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return Projector.WithdrawAsync(
            RecommendationTargetType.Event, integrationEvent.CommunityEventId, cancellationToken);
    }
}
