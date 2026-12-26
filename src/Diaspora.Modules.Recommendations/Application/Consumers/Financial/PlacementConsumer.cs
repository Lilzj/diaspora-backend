using Diaspora.Contracts.Events;
using Diaspora.Contracts.Financial.V1.Placements;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Financial;

/// <summary>
/// Gives a candidate what somebody pays for over it right now, whenever a message about a placement arrives
/// (24 Dec 2026).
/// <para>
/// <b>Asked, and not read from the message.</b> A candidate has one promotion and a subject can have several
/// placements, whose messages can arrive late, twice or in another order than they were sent. The end of one took off
/// what somebody had paid for with the next, and a short one took the place of a longer and stronger one.
/// </para>
/// </summary>
public abstract class PlacementConsumer<TIntegrationEvent> : RecommendationEventConsumer<TIntegrationEvent>
    where TIntegrationEvent : IIntegrationEvent
{
    private readonly IRunningPlacementReader _placements;

    protected PlacementConsumer(
        CandidateProjector projector, ISignalStore signals, IRunningPlacementReader placements)
        : base(projector, signals) => _placements = placements;

    protected override SignalSource Source => SignalSource.Financial;

    protected async Task FollowAsync(string subjectType, Guid subjectId, CancellationToken cancellationToken)
    {
        if (PlacementSubjectMap.Translate(subjectType) is not { } targetType)
        {
            return;
        }

        if (await _placements.FindStrongestAsync(subjectType, subjectId, cancellationToken) is { } running)
        {
            await Projector.PromoteAsync(
                targetType, subjectId, running.PriorityWeight, running.EndsAt, cancellationToken);
        }
        else
        {
            await Projector.EndPromotionAsync(targetType, subjectId, cancellationToken);
        }
    }
}
