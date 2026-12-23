using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Placements;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Consumers.Subjects;

/// <summary>
/// Ends placements over a home that was deleted, by its landlord or because their account was (22 Dec 2026).
/// <para>
/// Nothing else would. A let home has its own event, and until this one was heard an advertisement for a deleted
/// home ran to the end of its window, for a page that answers "not found".
/// </para>
/// </summary>
public sealed class HousingDeletedConsumer : SubjectRetirementConsumer<HousingDeletedIntegrationEvent>
{
    public HousingDeletedConsumer(
        IPlacementRepository placements,
        IPlacementFacts placementFacts,
        IUnitOfWork unitOfWork,
        IClock clock,
        ILogger<HousingDeletedConsumer> logger)
        : base(placements, placementFacts, unitOfWork, clock, logger)
    {
    }

    protected override MonetizationSubjectType SubjectType => MonetizationSubjectType.HousingListing;

    protected override string Reason => "The property was deleted.";

    protected override Guid? RetiredSubjectId(HousingDeletedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.ListingId;
    }
}
