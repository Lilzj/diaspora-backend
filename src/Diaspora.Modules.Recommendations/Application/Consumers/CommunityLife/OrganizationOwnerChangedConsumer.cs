using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Recommendations.Application.Consumers.CommunityLife;

/// <summary>
/// An organization was handed on.
/// <para>
/// Whoever a candidate belongs to is told they run it, is offered ways to promote it, and is never
/// recommended it. Its next publication would say whose it is as well, but until then, and there may
/// never be one, all of that would go on being the person's who handed it on.
/// </para>
/// </summary>
public sealed class OrganizationOwnerChangedConsumer
    : RecommendationEventConsumer<OrganizationOwnerChangedIntegrationEvent>
{
    public OrganizationOwnerChangedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.CommunityLife;

    protected override Task HandleAsync(
        OrganizationOwnerChangedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return Projector.ChangeOwnerAsync(
            RecommendationTargetType.Organization,
            integrationEvent.OrganizationId,
            UserId.From(integrationEvent.OwnerUserId),
            cancellationToken);
    }
}
