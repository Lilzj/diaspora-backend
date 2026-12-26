using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Microsoft.Extensions.Logging;
using Diaspora.Contracts.Housing.V1.Events;

namespace Diaspora.Modules.Financial.Application.Consumers.Subjects;

/// <summary>Ends placements over a fully let property.
/// <para>
/// A partially occupied property still has rooms to fill, so its highlight keeps running.
/// </para></summary>
public sealed class HousingOccupiedConsumer : SubjectRetirementConsumer<HousingOccupiedIntegrationEvent>
{
    public HousingOccupiedConsumer(PlacementSettlement settlement, IUnitOfWork unitOfWork, ILogger<HousingOccupiedConsumer> logger)
        : base(settlement, unitOfWork, logger)
    {
    }

    protected override MonetizationSubjectType SubjectType => MonetizationSubjectType.HousingListing;

    protected override string Reason => "The property was let.";

    protected override Guid? RetiredSubjectId(HousingOccupiedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.IsFullyOccupied ? integrationEvent.ListingId : null;
    }
}
