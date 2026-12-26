using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Consumers.Subjects;

/// <summary>Ends placements over a deleted guide.</summary>
public sealed class GuideDeletedConsumer : SubjectRetirementConsumer<GuideDeletedIntegrationEvent>
{
    public GuideDeletedConsumer(PlacementSettlement settlement, IUnitOfWork unitOfWork, ILogger<GuideDeletedConsumer> logger)
        : base(settlement, unitOfWork, logger)
    {
    }

    protected override MonetizationSubjectType SubjectType => MonetizationSubjectType.Guide;

    protected override string Reason => "The guide was deleted.";

    protected override Guid? RetiredSubjectId(GuideDeletedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.GuideId;
    }
}
