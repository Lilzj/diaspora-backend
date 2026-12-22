using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.CommunityLife;

/// <summary>
/// An organization left discovery: archived, suspended, or made private or unlisted by the people who run it.
/// Recommendations keeps its own copy of the name and summary, so it has to be told to stop showing them.
/// <para>
/// Publishing it again, or lifting the suspension, brings it back through
/// <see cref="OrganizationPublishedConsumer"/>.
/// </para>
/// </summary>
public sealed class OrganizationArchivedConsumer
    : RecommendationEventConsumer<OrganizationArchivedIntegrationEvent>
{
    public OrganizationArchivedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.CommunityLife;

    protected override Task HandleAsync(
        OrganizationArchivedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return Projector.WithdrawAsync(
            RecommendationTargetType.Organization, integrationEvent.OrganizationId, cancellationToken);
    }
}
