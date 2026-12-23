using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Jobs;

/// <summary>
/// A vacancy that people can no longer find leaves the feed: staff hid it, or its employer closed it. No other
/// edit is read. <see cref="JobPublishedConsumer"/> brings it back.
/// </summary>
public sealed class JobUpdatedConsumer : RecommendationEventConsumer<JobUpdatedIntegrationEvent>
{
    public JobUpdatedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.Jobs;

    protected override Task HandleAsync(
        JobUpdatedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.IsListedPublicly is false
            ? Projector.WithdrawAsync(RecommendationTargetType.Job, integrationEvent.JobId, cancellationToken)
            : Task.CompletedTask;
    }
}
