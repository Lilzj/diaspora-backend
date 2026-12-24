using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Jobs;

/// <summary>
/// A vacancy was edited. One that people can no longer find leaves the feed: staff hid it, or its employer closed
/// it. For one that they can, its card is rewritten as the vacancy is now.
/// <para>
/// <b>The closing date is part of the card.</b> A vacancy that is put off is suggested until its new date, and one
/// that is brought forward no longer than that.
/// </para>
/// <para>
/// <see cref="JobPublishedConsumer"/> adds a vacancy and brings it back. An edit does neither, and does not make
/// it look new.
/// </para>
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

        if (integrationEvent.IsListedPublicly is false)
        {
            return Projector.WithdrawAsync(
                RecommendationTargetType.Job, integrationEvent.JobId, cancellationToken);
        }

        // A message from before 24 Dec 2026 says nothing of the card.
        return integrationEvent.Title is not { } title
            ? Task.CompletedTask
            : Projector.RewriteAsync(
                RecommendationTargetType.Job,
                integrationEvent.JobId,
                new CandidateCard
                {
                    Title = title,
                    Summary = integrationEvent.Summary,
                    Slug = integrationEvent.Slug,
                    CategoryKey = integrationEvent.CategoryKey,
                    CountryCode = integrationEvent.CountryCode,
                    RegionName = integrationEvent.RegionName,
                    CityName = integrationEvent.CityName,
                    ExpiresAt = integrationEvent.ClosingAt
                },
                cancellationToken);
    }
}
