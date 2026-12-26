using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Microsoft.Extensions.Logging;
using Diaspora.Contracts.Marketplace.V1.Events;

namespace Diaspora.Modules.Financial.Application.Consumers.Subjects;

/// <summary>Ends placements over an archived marketplace listing.</summary>
public sealed class ListingArchivedConsumer : SubjectRetirementConsumer<ListingArchivedIntegrationEvent>
{
    public ListingArchivedConsumer(PlacementSettlement settlement, IUnitOfWork unitOfWork, ILogger<ListingArchivedConsumer> logger)
        : base(settlement, unitOfWork, logger)
    {
    }

    protected override MonetizationSubjectType SubjectType => MonetizationSubjectType.MarketplaceListing;

    protected override string Reason => "The listing was archived.";

    protected override Guid? RetiredSubjectId(ListingArchivedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.ListingId;
    }
}
