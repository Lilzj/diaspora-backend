using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.CommunityLife;

/// <summary>
/// The check on an organization was approved, or stands no longer. The organization says so, and every event that it
/// holds. One that its creator holds alone does not.
/// </summary>
public sealed class OrganizationVerifiedConsumer
    : RecommendationEventConsumer<OrganizationVerifiedIntegrationEvent>
{
    public OrganizationVerifiedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.CommunityLife;

    protected override Task HandleAsync(
        OrganizationVerifiedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return Projector.VouchAsync(
            integrationEvent.OrganizationId,
            integrationEvent.IsVerified,
            integrationEvent.OccurredAt,
            cancellationToken);
    }
}
