using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Financial.Application.Consumers.Subjects;

/// <summary>
/// Ends paid placements over a subject that is no longer there.
/// <para>
/// <b>The base every "the thing you paid to promote has gone" consumer derives from.</b> A listing
/// is sold, a job is closed, a property is let, an event is cancelled, a provider is archived — in
/// every case the placement over it is still running and still being counted, and nobody is served
/// by a featured rail advertising something that cannot be bought.
/// </para>
/// <para>
/// <b>Whatever state it is in (24 Dec 2026).</b> One that starts later, or that its buyer or a
/// decision has paused, used to stay behind over something nobody can find. A placement that has
/// ended does not start again, so a subject that is only out of sight for a while is not retired.
/// </para>
/// <para>
/// <b>The refund question is deliberately not asked here.</b> A seller whose item sold on day two of
/// a seven-day boost got what they paid for; a refund is a decision a person makes against the
/// payment. Ending the placement and refunding it are different operations and this is only the
/// first.
/// </para>
/// <para>
/// <b>Idempotent by construction.</b> The aggregate ignores an end on an already-ended placement, so
/// a redelivered event does nothing at all — which is what at-least-once delivery requires.
/// </para>
/// </summary>
public abstract class SubjectRetirementConsumer<TIntegrationEvent>
    : IntegrationEventHandler<TIntegrationEvent>
    where TIntegrationEvent : IIntegrationEvent
{
    private readonly PlacementSettlement _settlement;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger _logger;

    protected SubjectRetirementConsumer(PlacementSettlement settlement, IUnitOfWork unitOfWork, ILogger logger)
    {
        _settlement = settlement;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    /// <summary>What kind of thing this consumer's contract is about.</summary>
    protected abstract MonetizationSubjectType SubjectType { get; }

    /// <summary>
    /// The subject the event retires, or null when it retires nothing.
    /// <para>
    /// Null is normal and common: a provider whose status changed to "on holiday" has not gone
    /// anywhere, and a partially-let property is still worth promoting.
    /// </para>
    /// </summary>
    protected abstract Guid? RetiredSubjectId(TIntegrationEvent integrationEvent);

    /// <summary>Why, for the placement's own record.</summary>
    protected abstract string Reason { get; }

    protected override async Task HandleAsync(
        TIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (RetiredSubjectId(integrationEvent) is not { } subjectId || subjectId == Guid.Empty)
        {
            return;
        }

        var closed = await _settlement.RetireAsync(
            SubjectReference.Create(SubjectType, subjectId), Reason, cancellationToken);

        if (closed == 0)
        {
            return;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Closed {Count} placement(s) and unpaid purchase(s) over {SubjectType} {SubjectId}: {Reason}",
            closed,
            SubjectType,
            subjectId,
            Reason);
    }
}
