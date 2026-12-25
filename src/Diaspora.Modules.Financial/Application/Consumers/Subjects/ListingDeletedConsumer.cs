using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Consumers.Subjects;

/// <summary>Ends placements over a marketplace listing that was deleted while it was on sale.</summary>
public sealed class ListingDeletedConsumer : SubjectRetirementConsumer<ListingDeletedIntegrationEvent>
{
    public ListingDeletedConsumer(PlacementSettlement settlement, IUnitOfWork unitOfWork, ILogger<ListingDeletedConsumer> logger)
        : base(settlement, unitOfWork, logger)
    {
    }

    protected override MonetizationSubjectType SubjectType => MonetizationSubjectType.MarketplaceListing;

    protected override string Reason => "The listing was deleted.";

    protected override Guid? RetiredSubjectId(ListingDeletedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.ListingId;
    }
}
