using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Consumers.Subjects;

/// <summary>
/// Ends placements over an event that its organiser archived or deleted, which cancels nothing.
/// <para>
/// <b>Those two and nothing else.</b> The same message says that an event went back to a draft or that a moderator took
/// it out of sight, and it can come back from both.
/// </para>
/// </summary>
public sealed class EventArchivedConsumer : SubjectRetirementConsumer<EventArchivedIntegrationEvent>
{
    public EventArchivedConsumer(PlacementSettlement settlement, IUnitOfWork unitOfWork, ILogger<EventArchivedConsumer> logger)
        : base(settlement, unitOfWork, logger)
    {
    }

    protected override MonetizationSubjectType SubjectType => MonetizationSubjectType.Event;

    protected override string Reason => "The event was archived.";

    protected override Guid? RetiredSubjectId(EventArchivedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return !integrationEvent.IsModerationAction && integrationEvent.CurrentState is "Archived" or "Deleted"
            ? integrationEvent.CommunityEventId
            : null;
    }
}
