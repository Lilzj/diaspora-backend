using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Consumers.Subjects;

/// <summary>
/// Ends placements over an organisation that its owners archived or deleted.
/// <para>
/// <b>Those two and nothing else.</b> The same message says that an organisation is for its members only from now on or
/// that a moderator took it out of sight, and it can come back from both.
/// </para>
/// </summary>
public sealed class OrganizationArchivedConsumer : SubjectRetirementConsumer<OrganizationArchivedIntegrationEvent>
{
    public OrganizationArchivedConsumer(PlacementSettlement settlement, IUnitOfWork unitOfWork, ILogger<OrganizationArchivedConsumer> logger)
        : base(settlement, unitOfWork, logger)
    {
    }

    protected override MonetizationSubjectType SubjectType => MonetizationSubjectType.Organization;

    protected override string Reason => "The organisation was archived.";

    protected override Guid? RetiredSubjectId(OrganizationArchivedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return !integrationEvent.IsModerationAction && integrationEvent.CurrentState is "Archived" or "Deleted"
            ? integrationEvent.OrganizationId
            : null;
    }
}
