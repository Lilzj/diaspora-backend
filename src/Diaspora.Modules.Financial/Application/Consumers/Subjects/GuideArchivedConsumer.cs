using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Consumers.Subjects;

/// <summary>Ends placements over an archived guide.</summary>
public sealed class GuideArchivedConsumer : SubjectRetirementConsumer<GuideArchivedIntegrationEvent>
{
    public GuideArchivedConsumer(PlacementSettlement settlement, IUnitOfWork unitOfWork, ILogger<GuideArchivedConsumer> logger)
        : base(settlement, unitOfWork, logger)
    {
    }

    protected override MonetizationSubjectType SubjectType => MonetizationSubjectType.Guide;

    protected override string Reason => "The guide was archived.";

    protected override Guid? RetiredSubjectId(GuideArchivedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.GuideId;
    }
}
