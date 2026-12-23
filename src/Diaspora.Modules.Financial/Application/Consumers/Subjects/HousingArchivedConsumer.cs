using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Placements;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Consumers.Subjects;

/// <summary>
/// Ends placements over a home that was archived (22 Dec 2026), as <see cref="ListingArchivedConsumer"/> does for
/// something for sale.
/// <para>
/// A home somebody viewed or lived in outlives its landlord's account, archived and emptied. Its advertising must
/// not.
/// </para>
/// </summary>
public sealed class HousingArchivedConsumer : SubjectRetirementConsumer<HousingArchivedIntegrationEvent>
{
    public HousingArchivedConsumer(
        IPlacementRepository placements,
        IPlacementFacts placementFacts,
        IUnitOfWork unitOfWork,
        IClock clock,
        ILogger<HousingArchivedConsumer> logger)
        : base(placements, placementFacts, unitOfWork, clock, logger)
    {
    }

    protected override MonetizationSubjectType SubjectType => MonetizationSubjectType.HousingListing;

    protected override string Reason => "The property was archived.";

    protected override Guid? RetiredSubjectId(HousingArchivedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.ListingId;
    }
}
