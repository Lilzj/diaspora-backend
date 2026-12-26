using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Consumers.Subjects;

/// <summary>Ends placements over an event that has taken place.</summary>
public sealed class EventCompletedConsumer : SubjectRetirementConsumer<EventCompletedIntegrationEvent>
{
    public EventCompletedConsumer(PlacementSettlement settlement, IUnitOfWork unitOfWork, ILogger<EventCompletedConsumer> logger)
        : base(settlement, unitOfWork, logger)
    {
    }

    protected override MonetizationSubjectType SubjectType => MonetizationSubjectType.Event;

    protected override string Reason => "The event is over.";

    protected override Guid? RetiredSubjectId(EventCompletedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.CommunityEventId;
    }
}
