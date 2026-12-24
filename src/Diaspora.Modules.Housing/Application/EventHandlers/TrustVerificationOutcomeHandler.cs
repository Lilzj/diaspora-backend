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
        if (integrationEvent.Partial)
        {
            return _outcomes.ApplyAsync(
                integrationEvent.VerificationId,
                HousingVerificationState.Unverified,
                badge: null,
                integrationEvent.Details,
                integrationEvent.ApprovedAt,
                cancellationToken);
        }

        return _outcomes.ApplyAsync(
            integrationEvent.VerificationId,
            HousingVerificationState.Verified,

            // Trust's own name for the check, shown as it is and never interpreted.
            badge: integrationEvent.VerificationType,
            reason: null,
            integrationEvent.ApprovedAt,
            cancellationToken);
    }
}
