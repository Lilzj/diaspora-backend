using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Modules.Housing.Application.Services;
using Diaspora.Modules.Housing.Domain.Enums;

namespace Diaspora.Modules.Housing.Application.EventHandlers;

/// <summary>
/// Applies Trust's approval to the landlord or the property that asked. The only path to a verified mark in this module,
/// but for a landlord whom Trust had approved before they asked (<c>ApplyStandingVerification</c>).
/// </summary>
public sealed class TrustVerificationOutcomeHandler
    : IntegrationEventHandler<VerificationApprovedIntegrationEvent>
{
    private readonly TrustOutcomeApplier _outcomes;

    public TrustVerificationOutcomeHandler(TrustOutcomeApplier outcomes) => _outcomes = outcomes;

    protected override Task HandleAsync(
        VerificationApprovedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // Part of a claim earns no badge, but it is an answer, so the page stops reading Pending. Trust may
        // approve the rest of the same case later, which is why the mark keeps the case.
        return _outcomes.ApplyAsync(
            new TrustOutcome
            {
                VerificationId = integrationEvent.VerificationId,
                SubjectId = integrationEvent.SubjectId,
                MemberUserId = integrationEvent.UserId,
                VerificationType = integrationEvent.VerificationType,
                State = integrationEvent.Partial
                    ? HousingVerificationState.Unverified
                    : HousingVerificationState.Verified,
                Reason = integrationEvent.Details,
                DecidedAt = integrationEvent.ApprovedAt
            },
            cancellationToken);
    }
}
