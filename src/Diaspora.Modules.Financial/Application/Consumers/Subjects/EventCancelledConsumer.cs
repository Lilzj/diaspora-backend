using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Microsoft.Extensions.Logging;
using Diaspora.Contracts.CommunityLife.V1.Events;

namespace Diaspora.Modules.Financial.Application.Consumers.Subjects;

/// <summary>Ends placements over a cancelled community event.</summary>
public sealed class EventCancelledConsumer : SubjectRetirementConsumer<EventCancelledIntegrationEvent>
{
    public EventCancelledConsumer(PlacementSettlement settlement, IUnitOfWork unitOfWork, ILogger<EventCancelledConsumer> logger)
        : base(settlement, unitOfWork, logger)
    {
    }

    protected override MonetizationSubjectType SubjectType => MonetizationSubjectType.Event;

    protected override string Reason => "The event was cancelled.";

    protected override Guid? RetiredSubjectId(EventCancelledIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.CommunityEventId;
    }
}
