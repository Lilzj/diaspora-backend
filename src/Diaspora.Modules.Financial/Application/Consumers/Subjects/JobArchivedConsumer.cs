using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Consumers.Subjects;

/// <summary>
/// Ends placements over a job posting that was archived. One that is archived while it is open is never closed first.
/// </summary>
public sealed class JobArchivedConsumer : SubjectRetirementConsumer<JobArchivedIntegrationEvent>
{
    public JobArchivedConsumer(PlacementSettlement settlement, IUnitOfWork unitOfWork, ILogger<JobArchivedConsumer> logger)
        : base(settlement, unitOfWork, logger)
    {
    }

    protected override MonetizationSubjectType SubjectType => MonetizationSubjectType.Job;

    protected override string Reason => "The posting was archived.";

    protected override Guid? RetiredSubjectId(JobArchivedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.JobId;
    }
}
