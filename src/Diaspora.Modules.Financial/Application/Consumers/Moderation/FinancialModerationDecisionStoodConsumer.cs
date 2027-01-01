using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Moderation.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Policies;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Consumers.Moderation;

/// <summary>
/// Ends the paid placements over content that staff took down, once that decision stands (owner, 7 Nov 2026): the time
/// to appeal has passed, or the appeal was refused. Until then they are paused, and an appeal that is upheld brings them
/// back with their days (<see cref="FinancialModerationActionTakenConsumer"/>).
/// <para>
/// All of them, one that its buyer had paused as well: there is nothing left for it to promote. What was paid is not
/// returned. A message that is delivered twice finds nothing left to end.
/// </para>
/// </summary>
public sealed class FinancialModerationDecisionStoodConsumer
    : IntegrationEventHandler<ModerationDecisionStoodIntegrationEvent>
{
    private readonly PlacementSettlement _settlement;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<FinancialModerationDecisionStoodConsumer> _logger;

    public FinancialModerationDecisionStoodConsumer(
        PlacementSettlement settlement,
        IUnitOfWork unitOfWork,
        ILogger<FinancialModerationDecisionStoodConsumer> logger)
    {
        _settlement = settlement;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    protected override async Task HandleAsync(
        ModerationDecisionStoodIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (ModerationPlacementSubjects.Map(integrationEvent.ContentType) is not { } subjectType
            || integrationEvent.ContentId == Guid.Empty)
        {
            return;
        }

        var subject = SubjectReference.Create(subjectType, integrationEvent.ContentId);
        var closed = await _settlement.ForfeitAsync(subject, cancellationToken);

        if (closed == 0)
        {
            return;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "The decision in moderation case {CaseId} stands: closed {Count} placement(s) and unpaid purchase(s) over {Subject}.",
            integrationEvent.CaseId,
            closed,
            subject);
    }
}
