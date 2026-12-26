using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Jobs;

/// <summary>
/// The check on an employer was approved, or stands no longer. Every vacancy of theirs says so, and none of another
/// employer that the same member runs.
/// </summary>
public sealed class EmployerVerifiedConsumer : RecommendationEventConsumer<EmployerVerifiedIntegrationEvent>
{
    public EmployerVerifiedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.Jobs;

    protected override Task HandleAsync(
        EmployerVerifiedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return Projector.VouchAsync(
            integrationEvent.EmployerId,
            integrationEvent.IsVerified,
            integrationEvent.OccurredAt,
            cancellationToken);
    }
}
