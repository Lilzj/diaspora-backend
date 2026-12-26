using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.CommunityLife;

/// <summary>
/// An organization was edited: its card is rewritten as the organization is now, and so is what it is matched by.
/// <para>
/// <b>Only a publication adds an organization or brings one back</b>, which is
/// <see cref="OrganizationPublishedConsumer"/>. An edit does neither, and does not make it look new. It says nothing
/// of who vouches for the organization or how many belong to it, so that stays as it was.
/// </para>
/// </summary>
public sealed class OrganizationUpdatedConsumer
    : RecommendationEventConsumer<OrganizationUpdatedIntegrationEvent>
{
    public OrganizationUpdatedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.CommunityLife;

    protected override Task HandleAsync(
        OrganizationUpdatedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return Projector.RewriteAsync(
            RecommendationTargetType.Organization,
            integrationEvent.OrganizationId,
            new CandidateCard
            {
                Title = integrationEvent.Name,
                Summary = integrationEvent.Summary,
                Slug = integrationEvent.Slug,
                MediaReference = integrationEvent.LogoMediaId?.ToString(),
                CategoryKey = integrationEvent.OrganizationTypeKey,
                CountryCode = integrationEvent.CountryCode,
                RegionName = integrationEvent.RegionName,
                CityName = integrationEvent.CityName,
                NeighborhoodName = integrationEvent.NeighborhoodName
            },
            OrganizationCandidateMap.Attributes(integrationEvent.OrganizationTypeKey, integrationEvent.Languages),
            cancellationToken);
    }
}
