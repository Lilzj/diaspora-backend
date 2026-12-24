using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Location.V1;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Location.Application.Services;
using Diaspora.Modules.Location.Domain.Residency;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Location.Application.EventHandlers;

/// <summary>
/// Records a residency verification Trust has withdrawn for cause.
/// <para>
/// Same two routes to the country as the expiry handler: Trust's <c>TargetCountry</c> from
/// <b>B3.0.1</b> first, then identifier matching for payloads published before it.
/// </para>
/// <para>
/// Revocation is the one transition worth logging at information level: a withdrawn residency
/// removes a verified badge from a member's profile, and "why did my badge disappear" deserves
/// an answer in the logs.
/// </para>
/// </summary>
public sealed class VerificationRevokedProjectionHandler
    : IntegrationEventHandler<VerificationRevokedIntegrationEvent>
{
    private const string CountryVerificationType = "Country";

    private readonly ResidencyProjector _projector;
    private readonly IVerifiedResidencyRepository _residencies;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly ILogger<VerificationRevokedProjectionHandler> _logger;

    public VerificationRevokedProjectionHandler(
        ResidencyProjector projector,
        IVerifiedResidencyRepository residencies,
        IUnitOfWork unitOfWork,
        IClock clock,
        ILogger<VerificationRevokedProjectionHandler> logger)
    {
        _projector = projector;
        _residencies = residencies;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _logger = logger;
    }

    protected override async Task HandleAsync(
        VerificationRevokedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // Only part of it was approved, which proved no residency, so there is none to take back. The country may
        // have been proven since, by another check.
        if (integrationEvent.Partial)
        {
            return;
        }

        if (integrationEvent.ResidencyRestsOn is { } other && IsAboutACountry(integrationEvent))
        {
            await RestOnAsync(integrationEvent, other, cancellationToken);
            return;
        }

        var country = await ApplyByCountryAsync(integrationEvent, cancellationToken)
                      ?? await ApplyByVerificationIdAsync(integrationEvent, cancellationToken);

        if (country is null)
        {
            return;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Residency verification in {Country} revoked for {UserId}: {Reason}.",
            country, integrationEvent.UserId, integrationEvent.Reason);
    }

    private static bool IsAboutACountry(VerificationRevokedIntegrationEvent integrationEvent) =>
        string.Equals(
            integrationEvent.VerificationType, CountryVerificationType, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(integrationEvent.TargetCountry);

    /// <summary>
    /// Leaves the residency standing on the member's other check on the same country (24 Dec 2026). The row names one
    /// check, so it used to go with either of them.
    /// </summary>
    private async Task RestOnAsync(
        VerificationRevokedIntegrationEvent integrationEvent,
        StandingVerification other,
        CancellationToken cancellationToken)
    {
        var moved = await _projector.ApplyAsync(
            integrationEvent.UserId,
            integrationEvent.TargetCountry!,
            ResidencyVerificationState.Verified,
            other.VerificationId,
            integrationEvent.RevokedAt,
            _clock.UtcNow,
            other.ExpiresAt,
            reason: null,
            cancellationToken);

        if (moved)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>The B3.0.1 path. Returns the country when the projection changed.</summary>
    private async Task<string?> ApplyByCountryAsync(
        VerificationRevokedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        if (!IsAboutACountry(integrationEvent))
        {
            return null;
        }

        var applied = await _projector.ApplyAsync(
            integrationEvent.UserId,
            integrationEvent.TargetCountry!,
            ResidencyVerificationState.Revoked,
            integrationEvent.VerificationId,
            integrationEvent.RevokedAt,
            _clock.UtcNow,
            expiresAt: null,
            integrationEvent.Reason,
            cancellationToken);

        return applied ? integrationEvent.TargetCountry : null;
    }

    /// <summary>The pre-B3.0.1 path: match the row that recorded this verification id.</summary>
    private async Task<string?> ApplyByVerificationIdAsync(
        VerificationRevokedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        var residencies = await _residencies.ListByUserAsync(
            UserId.From(integrationEvent.UserId), cancellationToken);

        var match = residencies.FirstOrDefault(
            residency => residency.VerificationId == integrationEvent.VerificationId);

        if (match is null)
        {
            return null;
        }

        var tracked = await _residencies.GetAsync(
            match.UserId, match.CountryCode, cancellationToken);

        if (tracked is null)
        {
            return null;
        }

        var changed = tracked.Apply(
            ResidencyVerificationState.Revoked,
            integrationEvent.VerificationId,
            integrationEvent.RevokedAt,
            _clock.UtcNow,
            expiresAt: null,
            integrationEvent.Reason);

        return changed ? tracked.CountryCode.Value : null;
    }
}
